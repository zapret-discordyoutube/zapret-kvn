"""Какие хосты проверяются. По умолчанию ОДИН выбранный сервер (правило шлюза проверок: по кнопке — по одному серверу,
требование незаметности); все сохранённые (без повторов по host:port, naive первыми, не больше MAX_SERVERS) — только по явной отметке.

Контрольный хост не сохранённый сервер, а адрес, который отвечает везде (тот же, что у Android-версии)."""
from __future__ import annotations

from collections.abc import Iterable
from typing import Any

from ..runtime_logging import node_ref
from .model import Target

MAX_SERVERS = 6
CONTROL_HOST = "cp.cloudflare.com"


def from_nodes(nodes: Iterable[Any], control_host: str = CONTROL_HOST, control_port: int = 443,
               max_servers: int = MAX_SERVERS, *, selected_id: str | None = None, all_servers: bool = False) -> list[Target]:
    seen: set[str] = set()
    found: list[Target] = []
    nodes = list(nodes)
    if not all_servers:
        # Один сервер: выбранный; если выбора нет — первый naive, иначе первый по порядку.
        pick = next((n for n in nodes if selected_id and getattr(n, "id", None) == selected_id), None)
        if pick is None:
            pick = next((n for n in nodes if getattr(n, "scheme", "") == "naive"), nodes[0] if nodes else None)
        nodes = [pick] if pick is not None else []
    for node in nodes:
        host = str(getattr(node, "server", "") or "").strip()
        if not host:
            continue
        port = int(getattr(node, "port", 0) or 443)
        key = f"{host.lower()}:{port}"
        if key in seen:
            continue
        seen.add(key)
        found.append(Target(node_ref(getattr(node, "id", "")), host, port, kind=str(getattr(node, "scheme", "") or "")))
    chosen = sorted(found, key=lambda t: 0 if t.kind == "naive" else 1)[:max_servers]
    return [Target("ep-control", control_host, control_port, control=True, kind="control"), *chosen]
