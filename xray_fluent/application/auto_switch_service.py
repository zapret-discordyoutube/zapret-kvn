from __future__ import annotations

import time
from typing import TYPE_CHECKING

from .selection_source import SelectionSource

if TYPE_CHECKING:
    from .controller import AppController
    from ..profiles.models import Node


# Auto-switch leaves a server only when it is dead, never because traffic got
# slower: after a download ends, the speed naturally falls to a trickle and a
# speed threshold would read that as degradation and drop a healthy server.
# Traffic below this rate counts as "no payload flowing" for the dead-link check.
AUTO_SWITCH_IDLE_BPS = 1024.0
# Hysteria/TUIC use UDP/QUIC.  A TCP connect to their server port is not a
# functional health check for the tunnel and must not be used as a dead-link
# verdict; a dead Hysteria server is handled by the Hysteria failure observer.
UDP_NATIVE_TYPES = frozenset({"hysteria", "hysteria2", "tuic", "wireguard"})
AUTO_SWITCH_WARMUP_SEC = 20.0
AUTO_SWITCH_UDP_WARMUP_SEC = 45.0
# The metrics worker TCP-pings the active node: rarely while the link is fine,
# every ~3s once a ping fails or requests go unanswered.  This many seconds of
# continuously failing pings with no payload traffic mean a TCP link is dead.
AUTO_SWITCH_DEAD_LINK_SEC = 15.0
# Fast failover (owner 2026-11-29): a line that was just connected or switched to and stays silent is left after the
# metrics worker confirmed it (5 s of sending without an answer + one request through the tunnel), not after 15 more seconds of
# dead pings, and the 20 s warm-up is cut to this. The deadline is 5 s now; 3 s once the routes through Russia are gone.
AUTO_SWITCH_FRESH_SEC = 60.0
AUTO_SWITCH_FRESH_WARMUP_SEC = 5.0
AUTO_SWITCH_FRESH_DEAD_LINK_SEC = 0.0
# A line that failed is not tried again for 1 minute, then 5, then 10 (never banned for good).
AUTO_SWITCH_BACKOFF_SEC = (60.0, 300.0, 600.0)


def entry_key(host: str | None) -> str | None:
    """Which entry a line goes through: rows are named ``<id>.<entry>.<zone>`` so the second label is the entry, an IP or a
    short name is its own entry. Lines of one entry fail together, so a replacement prefers another entry."""

    value = str(host or "").strip().rstrip(".").lower()
    if not value:
        return None
    if all(ch.isdigit() or ch in ".:[]" for ch in value):
        return value
    labels = value.split(".")
    return labels[1] if len(labels) >= 3 else value


#: Start fallback (owner decision 2026-11-29, "Yes, fall back to another entry"): a line that answers nothing at a
#: connect is left after START_READY_SEC (instead of the 25 s tunnel check) when another line can be tried, and the
#: connect goes on with the next candidate: other entry first, back-off 1/5/10 min, at most START_FALLBACK_LINES lines
#: for one connect request (the selected one included), the same limit as Android's StartupFallbackPolicy.
START_READY_SEC = 5.0
START_FALLBACK_LINES = 3


def start_fallback_possible(controller) -> bool:
    """True when a failed connect may go on with another line."""

    settings = controller.state.settings
    if not settings.auto_switch_enabled or not getattr(settings, "auto_reconnect_enabled", True):
        return False
    if len(controller.state.nodes) < 2:
        return False
    return int(getattr(controller, "_start_fallback_tries", 0) or 0) < START_FALLBACK_LINES - 1


def start_ready_timeout(controller) -> float | None:
    """The shortened tunnel check of the selected line, or None (the full check) when no other line can be tried."""

    if not start_fallback_possible(controller):
        return None
    return START_READY_SEC if get_next_node_for_auto_switch(controller) is not None else None


def start_fallback_after_failure(controller) -> bool:
    """The selected line failed at a connect: take the next line and connect again. True when a new attempt was started."""

    if not start_fallback_possible(controller):
        controller._start_fallback_tries = 0
        return False
    failed = getattr(controller, "selected_node", None)
    next_node = get_next_node_for_auto_switch(controller)
    if failed is None or next_node is None:
        controller._start_fallback_tries = 0
        return False
    pause = note_line_failure(controller, failed, time.monotonic())
    controller._start_fallback_tries = int(getattr(controller, "_start_fallback_tries", 0) or 0) + 1
    controller._log(
        f"[start-fallback] {failed.name} answered nothing, out for {pause:.0f}s → connecting to {next_node.name} "
        f"(line {controller._start_fallback_tries + 1} of {START_FALLBACK_LINES})"
    )
    controller.status.emit("warning", f"Сервер «{failed.name}» не отвечает, подключаюсь к «{next_node.name}»")
    controller._desired_connected = True
    controller.set_selected_node(next_node.id, source=SelectionSource.AUTO_SWITCH)
    return True


def note_line_failure(controller, node, now: float) -> float:
    """Record that ``node`` was left as silent; returns how long it stays out of the candidate list."""

    book = getattr(controller, "_auto_switch_failures", None)
    if book is None:
        book = controller._auto_switch_failures = {}
    strikes = book.get(node.id, (0, 0.0))[0] + 1
    pause = AUTO_SWITCH_BACKOFF_SEC[min(strikes, len(AUTO_SWITCH_BACKOFF_SEC)) - 1]
    book[node.id] = (strikes, now + pause)
    return pause


def line_in_backoff(controller, node_id: str, now: float) -> bool:
    book = getattr(controller, "_auto_switch_failures", None) or {}
    return book.get(node_id, (0, 0.0))[1] > now


def transport_kind_for_node(node: Node | None) -> str:
    """Return the transport family used by auto-switch health policy.

    Hysteria 2 and TUIC are native UDP/QUIC outbounds.  Their URI still has a
    server and port, but opening that port over TCP does not prove that the
    actual tunnel works.  Keep this small classifier local to the policy layer
    so metrics and switching share the same contract.
    """

    outbound = node.outbound if node is not None and isinstance(node.outbound, dict) else {}
    native_type = str(outbound.get("type") or "").strip().lower()
    if native_type in UDP_NATIVE_TYPES:
        return "udp"

    protocol = str(outbound.get("protocol") or "").strip().lower()
    if protocol in UDP_NATIVE_TYPES:
        return "udp"
    if protocol:
        stream = outbound.get("streamSettings")
        stream = stream if isinstance(stream, dict) else {}
        network = str(stream.get("network") or "tcp").strip().lower()
        if network in {"kcp", "quic"}:
            return "udp"
    return "tcp"


def begin_auto_switch_warmup(controller: AppController, node: Node | None = None) -> None:
    """Start a fresh health observation window for a newly active node.

    This intentionally preserves the cycle/cooldown accounting and manual hold;
    it only discards samples belonging to the previous runtime generation.
    """

    now = time.monotonic()
    warmup = AUTO_SWITCH_UDP_WARMUP_SEC if transport_kind_for_node(node) == "udp" else AUTO_SWITCH_WARMUP_SEC
    controller._auto_switch_warmup_until = now + warmup
    controller._auto_switch_fresh_from = now + AUTO_SWITCH_FRESH_WARMUP_SEC
    controller._auto_switch_fresh_until = now + AUTO_SWITCH_FRESH_SEC
    controller._auto_switch_health_node_id = getattr(node, "id", None)
    controller._auto_switch_link_down_since = 0.0


def _transition_in_progress(controller: AppController) -> bool:
    """Return true while any connection transition owns the runtime."""

    return bool(
        getattr(controller, "_auto_switch_transitioning", False)
        or getattr(controller, "_transition_active", False)
        or getattr(controller, "_transition_pending", False)
        or getattr(controller, "_transition_runner", None) is not None
        or getattr(controller, "_hot_switch_runner", None) is not None
        or getattr(controller, "_connecting", False)
        or getattr(controller, "_disconnecting", False)
    )


def check_auto_switch(
    controller: AppController,
    down_bps: float,
    link_alive: bool | None = None,
    *,
    traffic_valid: bool = True,
) -> None:
    """Switch away from the active server only when it is dead.

    ``link_alive`` is the last TCP-ping verdict for the active node:
    True/False when the worker probes it, None when no probe is configured.
    A slow but working server is never switched.
    """
    settings = controller.state.settings
    if not settings.auto_switch_enabled or not settings.auto_reconnect_enabled:
        return
    if not controller.connected or controller._switching or controller._reconnecting:
        return
    if _transition_in_progress(controller):
        return
    if getattr(controller, "_auto_switch_manual_hold", False):
        return
    if len(controller.state.nodes) < 2:
        return
    if controller._auto_switch_exhausted:
        return

    now = time.monotonic()
    fresh = (
        float(getattr(controller, "_auto_switch_fresh_from", 0.0) or 0.0)
        <= now
        < float(getattr(controller, "_auto_switch_fresh_until", 0.0) or 0.0)
    )
    if now < float(getattr(controller, "_auto_switch_warmup_until", 0.0) or 0.0) and not fresh:
        return

    # A failed stats/API read is not an idle sample: never let an
    # observability gap count towards a dead-link verdict.
    if not traffic_valid:
        controller._auto_switch_link_down_since = 0.0
        return

    node = getattr(controller, "selected_node", None)
    # TCP reachability is intentionally not a dead-link verdict for Hysteria,
    # TUIC, WireGuard, or any other UDP/QUIC transport.
    if transport_kind_for_node(node) == "udp" or link_alive is not False or down_bps >= AUTO_SWITCH_IDLE_BPS:
        controller._auto_switch_link_down_since = 0.0
        return

    if controller._auto_switch_link_down_since == 0.0:
        controller._auto_switch_link_down_since = now
        return
    down_duration = now - controller._auto_switch_link_down_since
    if down_duration < (AUTO_SWITCH_FRESH_DEAD_LINK_SEC if fresh else AUTO_SWITCH_DEAD_LINK_SEC):
        return
    if now - controller._auto_switch_last_switch < settings.auto_switch_cooldown_sec:
        return
    controller._auto_switch_link_down_since = 0.0
    _execute_auto_switch(
        controller,
        now,
        f"[auto-switch] active server unreachable for {down_duration:.0f}s → switching",
    )


def _execute_auto_switch(controller: AppController, now: float, log_message: str) -> None:
    """Shared tail of both triggers: exhaustion guard, node pick, switch."""
    max_attempts = max(1, len(controller.state.nodes) - 1)
    if controller._auto_switch_cycle_attempts >= max_attempts:
        controller._auto_switch_exhausted = True
        controller.status.emit("warning", "Автопереключение остановлено: все серверы уже проверены")
        controller._log("[auto-switch] exhausted all nodes for current session")
        return

    next_node = get_next_node_for_auto_switch(controller)
    if not next_node:
        controller._log("[auto-switch] no eligible node for current session")
        return

    current = getattr(controller, "selected_node", None)
    if current is not None:
        pause = note_line_failure(controller, current, now)
        controller._log(f"[auto-switch] {current.name} is out for {pause:.0f}s")
    controller._auto_switch_last_switch = now
    controller._auto_switch_cycle_attempts += 1
    controller._auto_switch_transitioning = True
    controller._log(f"{log_message} to {next_node.name}")
    controller.auto_switch_triggered.emit(next_node.name)

    # П4 (AC11/AC12): единый путь переключения — set_selected_node сам делает
    # selection_changed/schedule_save, пробует горячий свитч и при неудаче
    # честно падает в очередь переходов. Автоматический источник сохраняет
    # учёт cooldown/cycle (анти-дребезг, A6), выставленный выше.
    controller.set_selected_node(next_node.id, source=SelectionSource.AUTO_SWITCH)


def get_next_node_for_auto_switch(controller: AppController) -> Node | None:
    current_id = controller.state.selected_node_id
    nodes = controller.state.nodes
    if not nodes:
        return None
    now = time.monotonic()
    current = next((node for node in nodes if node.id == current_id), None)
    current_entry = entry_key(getattr(current, "server", None)) if current is not None else None
    fresh_nodes = [node for node in nodes if node.id != current_id and not line_in_backoff(controller, node.id, now)]

    def other_entry_first(items: list[Node]) -> list[Node]:
        # Lines of the entry that just failed come last (still allowed when nothing else is left).
        return sorted(items, key=lambda node: entry_key(getattr(node, "server", None)) == current_entry and current_entry is not None)

    candidates = [node for node in fresh_nodes if node.is_alive is True and node.speed_mbps is not None and node.speed_mbps > 0]
    if candidates:
        best = other_entry_first(sorted(candidates, key=lambda node: -node.speed_mbps))
        return best[0]

    candidates = [node for node in fresh_nodes if node.is_alive is True]
    if candidates:
        ranked = sorted(candidates, key=lambda node: node.ping_ms if node.ping_ms is not None else float("inf"))
        return other_entry_first(ranked)[0]

    current_idx: int | None = None
    for idx, node in enumerate(nodes):
        if node.id == current_id:
            current_idx = idx
            break
    ordered = nodes if current_idx is None else nodes[current_idx + 1 :] + nodes[:current_idx]
    ordered = [node for node in ordered if node.id != current_id and not line_in_backoff(controller, node.id, now)]
    return other_entry_first(ordered)[0] if ordered else None
