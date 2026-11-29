"""Шаг «настоящий клиент»: тот же stock naive.exe, что и в подключении, с конфигом из ТОЙ ЖЕ функции ``helper_config``.

Учётные данные ПОДДЕЛЬНЫЕ и случайные на каждую попытку: настоящий логин и пароль сюда не попадают и в журнал попасть не могут.
Рабочий сервер отвечает на поддельный вход HTTP-ошибкой; для проверки это успех: туннель с настоящим видом клиента поднялся.

Известное отличие от работающего клиента, оно записывается в журнал: в приложении адрес сервера может быть закреплён
(host-resolver-rules, доверенный DoH), здесь naive разрешает имя сам. TLS, а значит и отпечаток, в обоих случаях у naive.
"""
from __future__ import annotations

import json
import os
import re
import secrets
import socket
import struct
import subprocess
import tempfile
import threading
import time
from pathlib import Path

from ...engines.naive.key import NaiveKey, helper_config
from .model import Attempt, Outcome, Step, Target

DEADLINE_S = 10.0
LISTEN_WAIT_S = 3.0
OUTPUT_GRACE_S = 0.4
MAX_LINES = 200
_ERROR_TOKEN = re.compile(r"ERR_[A-Z0-9_]+")
_HARMLESS = {"ERR_SOCKS_CONNECTION_FAILED"}  # шум собственной проверки готовности клиента, не вердикт о сервере


def classify(socks_reply: int | None, lines: list[str]) -> tuple[Outcome, str]:
    """Что сказал клиент -> исход. Чистая функция, проверена на настоящих строках."""
    tokens = [m for line in lines for m in _ERROR_TOKEN.findall(line)]
    token = next((t for t in tokens if t not in _HARMLESS), None)
    if token is not None:
        if token in {"ERR_TIMED_OUT", "ERR_CONNECTION_TIMED_OUT"}:
            return Outcome.SILENT, token
        if token == "ERR_CONNECTION_RESET":
            return Outcome.RESET, token
        if token in {"ERR_CONNECTION_CLOSED", "ERR_EMPTY_RESPONSE"}:
            return Outcome.CLOSED, token
        if token == "ERR_CONNECTION_REFUSED":
            return Outcome.REFUSED, token
        if token in {"ERR_NAME_NOT_RESOLVED", "ERR_NAME_RESOLUTION_FAILED"}:
            return Outcome.DNS_FAILED, token
        if token in {"ERR_ADDRESS_UNREACHABLE", "ERR_INTERNET_DISCONNECTED", "ERR_NETWORK_CHANGED"}:
            return Outcome.UNREACHABLE, token
        if token in {"ERR_PROXY_AUTH_REQUESTED", "ERR_PROXY_AUTH_UNSUPPORTED", "ERR_TUNNEL_CONNECTION_FAILED",
                     "ERR_PROXY_CERTIFICATE_INVALID", "ERR_UNEXPECTED_PROXY_AUTH"}:
            return Outcome.TUNNEL_UP, token  # сервер ответил на поддельный вход
        if token.startswith(("ERR_SSL_", "ERR_CERT_")):
            return Outcome.ALERT, token
        return Outcome.CLOSED, token
    if socks_reply == 0:
        return Outcome.TUNNEL_UP, "socks_ok"
    if socks_reply is not None:
        # ответ без известного кода ошибки ничего не доказывает: в успех не повышается
        return Outcome.CLOSED, f"socks_reply={socks_reply}_no_error_token"
    return Outcome.SILENT, "no_answer_before_deadline"


def _socks_connect(port: int, user: str, password: str, host: str, target_port: int, budget: float) -> int | None:
    try:
        with socket.create_connection(("127.0.0.1", port), timeout=1.0) as sock:
            sock.settimeout(max(0.5, budget))
            sock.sendall(b"\x05\x01\x02")
            if sock.recv(2) != b"\x05\x02":
                return None
            u, p = user.encode(), password.encode()
            sock.sendall(b"\x01" + bytes([len(u)]) + u + bytes([len(p)]) + p)
            if sock.recv(2)[1:2] != b"\x00":
                return None
            name = host.encode()
            sock.sendall(b"\x05\x01\x00\x03" + bytes([len(name)]) + name + struct.pack(">H", target_port))
            reply = sock.recv(2)
            return reply[1] if len(reply) == 2 else None
    except (socket.timeout, OSError):
        return None


class NaiveClientProbe:
    def __init__(self, executable: Path | None, deadline: float = DEADLINE_S, runtime_dir: Path | None = None) -> None:
        self._exe = executable
        self._deadline = deadline
        self._runtime_dir = runtime_dir

    def attempt(self, target: Target) -> Attempt:
        started = time.time()

        def done(outcome: Outcome, detail: str = "") -> Attempt:
            return Attempt(Step.REAL_CLIENT, outcome, max(0, int((time.time() - started) * 1000)), detail, started)

        if self._exe is None or not self._exe.is_file():
            return done(Outcome.NOT_RUN, "client_binary_missing")
        listen_user, listen_pass = secrets.token_hex(8), secrets.token_hex(16)
        key = NaiveKey(secrets.token_hex(8), secrets.token_urlsafe(32), target.host, target.port, 1, "")
        with socket.socket() as probe:
            probe.bind(("127.0.0.1", 0))
            port = probe.getsockname()[1]
        config = helper_config(key, relay_port=port, relay_username=listen_user, relay_password=listen_pass)
        config.setdefault("log", "")
        directory = self._runtime_dir or Path(tempfile.gettempdir())
        directory.mkdir(parents=True, exist_ok=True)
        fd, name = tempfile.mkstemp(prefix="path_test_naive_", suffix=".json", dir=str(directory))
        config_path = Path(name)
        with os.fdopen(fd, "wb") as handle:
            handle.write(json.dumps(config, separators=(",", ":")).encode("utf-8"))
        lines: list[str] = []
        secrets_to_hide = (key.client_id, key.secret, listen_user, listen_pass)
        flags = getattr(subprocess, "CREATE_NO_WINDOW", 0)
        try:
            process = subprocess.Popen(
                [str(self._exe), str(config_path)], cwd=str(self._exe.parent), stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT, creationflags=flags,
            )
        except OSError as exc:
            config_path.unlink(missing_ok=True)
            return done(Outcome.NOT_RUN, f"client_start_failed:{type(exc).__name__}")

        def read() -> None:
            try:
                for raw in iter(process.stdout.readline, b""):
                    if len(lines) < MAX_LINES:
                        text = raw.decode("utf-8", "replace").rstrip()
                        for hidden in secrets_to_hide:
                            text = text.replace(hidden, "<hidden>")
                        lines.append(text)
            except (OSError, ValueError):
                pass

        reader = threading.Thread(target=read, name="path-test-naive-output", daemon=True)
        reader.start()
        try:
            if not self._wait_listening(port, process):
                return done(Outcome.NOT_RUN, "client_not_listening")
            reply = _socks_connect(port, listen_user, listen_pass, "example.com", 443,
                                   self._deadline - (time.time() - started))
            reader.join(OUTPUT_GRACE_S)
            outcome, detail = classify(reply, list(lines))
            return done(outcome, detail)
        finally:
            # конфиг с поддельным секретом сразу убирается с диска: naive его уже прочитал
            config_path.unlink(missing_ok=True)
            process.kill()
            try:
                process.wait(timeout=3)
            except subprocess.TimeoutExpired:
                pass
            reader.join(1.0)
            if process.stdout is not None:
                process.stdout.close()

    @staticmethod
    def _wait_listening(port: int, process: subprocess.Popen) -> bool:
        until = time.time() + LISTEN_WAIT_S
        while time.time() < until:
            if process.poll() is not None:
                return False
            try:
                with socket.create_connection(("127.0.0.1", port), timeout=0.2):
                    return True
            except OSError:
                time.sleep(0.05)
        return False
