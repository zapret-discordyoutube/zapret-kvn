"""Сетевые вызовы приложения — только в известных местах.

Требование незаметности (шлюз проверок, ``xray_fluent/network/probe_gate.py``):
приложение само не стучится ни к серверам, ни к сторонним сайтам, кроме мест,
которые прошли разбор. Новый ``create_connection``/``getaddrinfo``/``urlopen``
в другом модуле роняет этот тест: сначала реши, через какое правило шлюза идёт
новая проверка (текущий сервер — по сигналу, кандидат — в замене, по кнопке —
по одному), потом добавь модуль сюда с причиной.
"""

from __future__ import annotations

import ast
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1] / "xray_fluent"

PRIMITIVES = {
    "create_connection", "getaddrinfo", "gethostbyname", "gethostbyname_ex",
    "urlopen", "build_opener", "OpenerDirector", "HTTPSConnection", "HTTPConnection",
    "socket",  # только вызов socket.socket(...)
}

# модуль → разрешённые примитивы. Причина — в комментарии.
ALLOWED: dict[str, set[str]] = {
    # «Проверить соединение» (владелец 2026-11-29, docs/PATH_TEST.md): только по нажатию кнопки, по ОДНОМУ выбранному серверу
    # (все сохранённые — по явной отметке, по очереди, с паузой 10–20 с между серверами, с отменой; каждая проверка идёт в
    # журнал шлюза). DNS, TCP и платформенный TLS к проверяемому хосту и к контрольному cp.cloudflare.com; настоящий клиент —
    # stock naive.exe с поддельными учётными данными (loopback-порт и сокет к его SOCKS).
    "diagnostics/path_test/steps.py": {"create_connection", "getaddrinfo"},
    "diagnostics/path_test/naive_probe.py": {"create_connection", "socket"},
    # Локальные порты: свободен ли порт на 127.0.0.1 перед запуском ядра.
    "application/connection_service.py": {"socket"},
    "application/controller.py": {"socket"},
    "application/port_allocator.py": {"socket"},
    "engines/singbox/runtime_planner.py": {"socket"},
    # API ядра на 127.0.0.1 (clash/selector), готовность локальных портов;
    # подтверждение обрыва — один запрос через локальный прокси ядра (внутри
    # туннеля) и только по сигналу «запросы без ответа».
    "diagnostics/live_metrics_worker.py": {"urlopen", "build_opener"},
    "platform/windows/process_traffic_collector.py": {"urlopen"},
    "engines/singbox/selector_api.py": {"build_opener"},
    "engines/sidecar/readiness.py": {"create_connection"},
    # Только 127.0.0.1: после отказа «xray api» — открыт ли локальный порт API ядра (в журнал).
    "engines/xray/balancer_api.py": {"create_connection"},
    "network/proxy_readiness.py": {"create_connection"},
    # Проверки через локальный SOCKS ядра — внутри туннеля.
    "engines/socks_probe.py": {"create_connection"},
    # «Проверить сайт»: домен вводит пользователь, по нажатию.
    "application/route_check.py": {"getaddrinfo"},
    # Адрес выбранного сервера: DoH, системный резолвер — только если DoH не ответил.
    "network/bootstrap_dns.py": {"HTTPSConnection", "getaddrinfo"},
    # Подписка: https напрямую или через туннель; http:// — только через туннель.
    "importer/subscription_http.py": {"build_opener"},
    # Причина отказа подписки: один раз, когда ни один маршрут не ответил (сигнал
    # «нет ответа»), и только к хосту самой подписки и к www.gstatic.com (та же
    # цель, что у замера задержки). DNS → TCP → TLS напрямую и CONNECT через
    # локальный прокси VPN; узлы-серверы не затрагиваются.
    "network/fetch_diagnosis.py": {"create_connection", "getaddrinfo", "socket"},
    # Отчёты о подключениях (решение владельца 19.11.2026, docs/CLIENT_REPORTS.md): только
    # reports.zapret.moe и только после настоящей попытки подключения к серверу сервиса —
    # отчёт напрямую, без ответа — через локальный прокси VPN; токен сети — только напрямую.
    # Проверка VLESS идёт через engines/socks_probe.py (внутри туннеля).
    "client_reports/reporter.py": {"build_opener"},
    # Вход через WARP (владелец 2026-11-27): один запрос на http://cp.cloudflare.com/generate_204 через локальный HTTP-порт
    # ядра, то есть внутри туннеля, через 25 с после подключения со входом и ещё дважды с паузой 12 с, пока предыдущий не прошёл.
    # Решает, что вход не пропускает трафик и подключение идёт без него; серверы не затрагиваются.
    "network/warp_hop_health.py": {"build_opener"},
    # Проверка пути после неудачного подключения (решение владельца 19.11.2026): только после
    # отказа и не чаще раза в 10 минут на сервер, только без TUN. TCP до сервера и его IP на 443,
    # один ClientHello с настоящим, нейтральным (ya.ru, vk.com, www.gosuslugi.ru) и настоящим
    # именем на нашем фронте пула; системный DNS против DoH. Заморозка — до 64 КБ файла замера
    # скорости через локальный прокси VPN, только после удачи у сервера сервиса.
    "client_reports/probe.py": {"build_opener", "create_connection", "getaddrinfo"},
    # Обновления приложения и ядер — наш сервер обновлений и GitHub, HTTPS.
    "network/http_utils.py": {"build_opener", "urlopen"},
    "updates/app_updater.py": {"build_opener"},
    "updates/release_watch.py": {"urlopen"},
    "updates/update_checker.py": {"urlopen"},
    "engines/singbox/core_updater.py": {"urlopen"},
    "engines/xray/core_updater.py": {"urlopen"},
    # Смена сети: UDP connect без отправки пакетов (выбор интерфейса).
    "network/network_monitor.py": {"socket"},
    # Проверки серверов — правила шлюза: пинг по кнопке по одному с паузой,
    # скорость по кнопке с паузой и кандидат умной замены в бюджете шлюза.
    # Registers the WARP entry hop's Cloudflare account (api.cloudflareclient.com), the TLS ClientHello cut by hand.
    "network/warp_registration.py": {"create_connection"},
    "network/ping_worker.py": {"create_connection"},
    # Пинг: тёплый запрос через временное ядро проверяемого сервера (HTTP
    # CONNECT к локальному прокси) — внутри туннеля, по кнопке, по одному.
    "network/latency_probe.py": {"HTTPSConnection"},
    "network/speed_test_worker.py": {"build_opener", "create_connection", "socket"},
    # «Подобрать» маскировки: только по кнопке, через локальный прокси ядра (внутри туннеля) или TUN,
    # одна цель (файл замера скорости), по одному, с паузами 1,5-4 с; к серверам VPN не обращается.
    "application/masking_tune_service.py": {"build_opener"},
    # Карточка сервисов в тесте скорости: HTTP CONNECT к известным сервисам через
    # временный локальный прокси проверяемого узла — внутри туннеля, по кнопке.
    "network/service_check.py": {"HTTPSConnection"},
    "network/connectivity_test.py": {"build_opener"},
}


def _calls(path: Path) -> set[str]:
    found: set[str] = set()
    for node in ast.walk(ast.parse(path.read_text(encoding="utf-8"))):
        if not isinstance(node, ast.Call):
            continue
        func = node.func
        if isinstance(func, ast.Attribute):
            name = func.attr
            if name == "socket" and not (isinstance(func.value, ast.Name) and func.value.id == "socket"):
                continue
        elif isinstance(func, ast.Name):
            name = func.id
            if name == "socket":
                continue
        else:
            continue
        if name in PRIMITIVES:
            found.add(name)
    return found


class NetworkEgressAllowlistTest(unittest.TestCase):
    def test_network_primitives_only_in_reviewed_modules(self) -> None:
        unexpected: list[str] = []
        for path in sorted(ROOT.rglob("*.py")):
            if "__pycache__" in path.parts:
                continue
            module = path.relative_to(ROOT).as_posix()
            extra = _calls(path) - ALLOWED.get(module, set())
            if extra:
                unexpected.append(f"{module}: {sorted(extra)}")
        self.assertEqual(unexpected, [], "сетевой вызов вне разобранных мест — см. docstring теста")

    def test_allowlist_has_no_stale_entries(self) -> None:
        stale = [module for module in ALLOWED if not (ROOT / module).is_file() or not _calls(ROOT / module)]
        self.assertEqual(stale, [])


if __name__ == "__main__":
    unittest.main()
