from __future__ import annotations

from concurrent.futures import ThreadPoolExecutor
from copy import deepcopy
import ipaddress
import json
import os
import time

from PyQt6.QtCore import QObject, QProcess, QTimer, pyqtSignal

from ...constants import AMNEZIA_PATH_DEFAULT
from ...diagnostics.export import capture_runtime_config
from ...diagnostics.runtime_logging import RuntimeNodeIdentity, redact_runtime_log, register_server_aliases
from ...network import server_family
from ...network.bootstrap_dns import resolve_bootstrap
from ...application.async_steps import (
    TransitionSteps,
    run_in_worker,
    run_steps_blocking,
    sleep_ms,
    wait_process_finished,
    wait_process_started,
)
from ...platform.windows.subprocess_utils import sleep_with_events
from ...platform.windows import win_netinfo
from ..socks_probe import HTTPS_ENDPOINTS, probe_https
from ..health_check import BackgroundHealthCheck
from ..sidecar import wait_for_loopback_relay_steps


PROBES = HTTPS_ENDPOINTS


def _first_peer_ipv4(config: dict) -> str | None:
    """The AWG server's IPv4 literal, if the config already carries one.

    Used to ask the OS which interface reaches the server (GetBestInterfaceEx),
    which returns the physical uplink even while a tunnel holds the default
    route. Peer addresses are resolved to IPs before the core sees them.
    """
    for peer in ((config or {}).get("endpoint") or {}).get("peers") or []:
        # With IPv6 first the peer leads with IPv6 and carries its IPv4 as
        # race_address; either one names the physical uplink.
        for key in ("address", "race_address"):
            address = str((peer or {}).get(key) or "").strip()
            try:
                ipaddress.IPv4Address(address)  # raises on hostname / IPv6
            except (ValueError, TypeError):
                continue
            return address
        return None
    return None


def _resolve_peer_addresses(host: str) -> list[str]:
    """Адреса WG/AWG-сервера доверенным путём; пустой список — пусть пробует ядро."""

    try:
        addresses = list(resolve_bootstrap(host).addresses)
    except OSError:
        return []
    # Логи маскируют адреса сервера так же, как его имя: учим их до старта ядра.
    register_server_aliases(host, addresses)
    return sorted(addresses, key=lambda value: (ipaddress.ip_address(value).version, value))


def _resolve_peer(host: str) -> str | None:
    """Адрес WG/AWG-сервера доверенным путём; ``None`` — пусть пробует ядро."""

    ordered = _resolve_peer_addresses(host)
    return ordered[0] if ordered else None


def peer_family_race(host: str, addresses: list[str]) -> tuple[str, str | None]:
    """IPv6 к серверу первым для WG/AWG: адрес пира и адрес другого семейства для гонки.

    Первое рукопожатие ``zapret-amnezia.exe`` шлёт на оба адреса, сервер отвечает
    на одну копию (вторая для него повтор), и сессия остаётся на семействе, которое
    ответило (``runtime/amnezia/family_race.go``). Первым идёт семейство из памяти
    (``server_family.MEMORY``): то, что ответило последним, а без памяти — IPv6.
    """

    ordered = server_family.order_addresses(host, addresses, ipv6_first=True, memory=server_family.MEMORY)
    if not ordered:
        return "", None
    return ordered[0], server_family.has_other_family(ordered, ordered[0])


def resolve_peers_steps(payload: dict, *, ipv6_first: bool = False) -> TransitionSteps:
    """Заменить имена пиров адресами до запуска ядра.

    Ядро разрешает имя пира открытым запросом к DNS физического адаптера —
    ровно тем путём, который провайдер перехватывает и подменяет. Имя поэтому
    разрешается здесь: DoH по IP без SNI, затем системный резолвер, затем
    запомненный адрес. Если не удалось, имя остаётся как есть, и ядро делает
    прежнюю попытку само.
    """

    peers = ((payload or {}).get("endpoint") or {}).get("peers") or []
    race_host = None
    for peer in peers:
        if not isinstance(peer, dict):
            continue
        host = str(peer.get("address") or "").strip()
        if not host:
            continue
        try:
            ipaddress.ip_address(host)
            continue
        except ValueError:
            pass
        addresses = yield run_in_worker(lambda host=host: _resolve_peer_addresses(host))
        if not addresses:
            continue
        # Гонка семейств — только у единственного пира (так проверяет и ядро).
        if ipv6_first and len(peers) == 1:
            address, other = peer_family_race(host, addresses)
            peer["address"] = address
            if other:
                peer["race_address"] = other
                race_host = host
        else:
            peer["address"] = addresses[0]
    return race_host


def physical_network(dest_ipv4: str | None = None, *, attempts: int = 5, retry_delay: float = 0.3) -> dict:
    """Resolve the physical uplink the AWG UDP socket must bind to.

    The owned Go core binds via ``IP_UNICAST_IF`` and hard-requires a valid,
    non-zero interface index (there is no default-bind fallback), so this must
    return a real physical interface. Resolution asks the OS which interface
    reaches ``dest_ipv4`` (``GetBestInterfaceEx``) — the authoritative
    default-route decision — instead of spawning PowerShell (~500 ms, and its
    ``HardwareInterface`` filter wrongly excluded Hyper-V / WSL / Docker
    ``vEthernet`` uplinks). The uplink can be briefly unavailable during a
    network transition, so a transient miss is retried instead of aborting.
    """
    if os.name != "nt":
        return {"interface_index": 0, "bootstrap_dns": []}
    target = dest_ipv4 or win_netinfo._DEFAULT_PROBE_DESTINATION
    last_error: Exception | None = None
    for attempt in range(max(1, attempts)):
        try:
            resolved = win_netinfo.resolve_physical_uplink(target)
        except win_netinfo.WinNetInfoError as exc:
            last_error, resolved = exc, None
        if resolved is not None:
            index, bootstrap_dns = resolved
            return {"interface_index": index, "bootstrap_dns": bootstrap_dns}
        if attempt + 1 < max(1, attempts):
            sleep_with_events(retry_delay)
    detail = f" ({last_error})" if last_error is not None else ""
    raise OSError("Physical interface for Amnezia UDP transport not found" + detail)


def physical_network_steps(
    dest_ipv4: str | None = None, *, attempts: int = 5, retry_delay: float = 0.3
) -> TransitionSteps:
    """Step version of :func:`physical_network`: WinAPI lookups in the worker pool."""
    if os.name != "nt":
        return {"interface_index": 0, "bootstrap_dns": []}
    target = dest_ipv4 or win_netinfo._DEFAULT_PROBE_DESTINATION

    def resolve():
        try:
            return win_netinfo.resolve_physical_uplink(target), None
        except win_netinfo.WinNetInfoError as exc:
            return None, exc

    last_error: Exception | None = None
    for attempt in range(max(1, attempts)):
        resolved, error = yield run_in_worker(resolve)
        if error is not None:
            last_error = error
        if resolved is not None:
            index, bootstrap_dns = resolved
            return {"interface_index": index, "bootstrap_dns": bootstrap_dns}
        if attempt + 1 < max(1, attempts):
            yield sleep_ms(int(retry_delay * 1000))
    detail = f" ({last_error})" if last_error is not None else ""
    raise OSError("Physical interface for Amnezia UDP transport not found" + detail)


#: How long the first handshake is waited for: three WireGuard attempts at about 0, 5 and 10 s.
HANDSHAKE_WAIT_S = 12.0
#: Through the WARP entry the helper's UDP first needs the hop's tunnel (a start whose WireGuard stalls on its first address moves
#: to the next candidate after 3-8 s, MASQUE after more): the real server behind the hop missed the 12 s on the release gate
#: (0.8.132 and 0.8.133 full runs, 2026-11-27: "transition connect failed" at 14 s while the same test passed alone in 12 s).
HANDSHAKE_WAIT_THROUGH_HOP_S = 30.0


def handshake_wait_seconds(through_hop: bool) -> float:
    return HANDSHAKE_WAIT_THROUGH_HOP_S if through_hop else HANDSHAKE_WAIT_S


class AmneziaManager(QObject):
    log_received = pyqtSignal(str)
    error = pyqtSignal(str)
    warning = pyqtSignal(str)
    failure = pyqtSignal(object)
    stopped = pyqtSignal(int)
    state_changed = pyqtSignal(bool)
    #: Set by the controller before a start: longer when the helper's UDP goes through the WARP entry (`handshake_wait_seconds`).
    handshake_wait_s: float = HANDSHAKE_WAIT_S

    def __init__(self, parent=None):
        super().__init__(parent)
        self._process = QProcess(self)
        self._process.setProcessChannelMode(QProcess.ProcessChannelMode.MergedChannels)
        self._process.readyReadStandardOutput.connect(self._read)
        self._process.finished.connect(self._finished)
        self._process.errorOccurred.connect(self._process_error)
        self._running = False
        self._expected = False
        self._failed = False
        self._relay_ready = False
        self._buffer = b""
        self._identity: dict = {}
        self._context: RuntimeNodeIdentity | None = None
        self.stats: dict = {}
        self.diagnostic_config = None
        self._is_current = None
        self._health = BackgroundHealthCheck(self)
        self._pending_front_config = None
        # IPv6 к серверу первым (controller): гонка семейств у единственного пира.
        self.server_ipv6_first = False
        self._race_host: str | None = None
        self._answered_family: int | None = None
        self.last_failure: tuple[str, str] | None = None

    @property
    def is_running(self) -> bool:
        return self._running and not self._failed and self._process.state() != QProcess.ProcessState.NotRunning

    def _report(self, stage: str, raw: str) -> None:
        from ...diagnostics.runtime_errors import core_failure
        clean = redact_runtime_log(raw)
        identity = self._context.fields() if self._context else ""
        message = f"[amnezia][stage={stage} {identity}] {clean}"
        if self.last_failure is None:
            # The first report of an attempt is its cause; later ones are fallout.
            self.last_failure = (stage, clean)
        self.log_received.emit(message)
        self.error.emit(message)
        self.failure.emit(core_failure("amnezia", stage, clean, **self._identity))

    @property
    def process_alive(self) -> bool:
        """A spawned process exists, even if readiness was never confirmed."""
        return self._process.state() != QProcess.ProcessState.NotRunning

    def start(self, config: dict, relay_port: int, *, context=None, session_generation=0, target_generation=0, is_current=None) -> bool:
        # Синхронный драйвер тех же шагов — только для shutdown/тестов.
        return bool(run_steps_blocking(self.start_steps(
            config, relay_port, context=context, session_generation=session_generation,
            target_generation=target_generation, is_current=is_current)))

    def start_steps(self, config: dict, relay_port: int, *, context=None, session_generation=0, target_generation=0,
                    is_current=None) -> TransitionSteps:
        if not (yield from self.stop_steps()):
            return False
        self._expected = self._failed = self._relay_ready = False
        self.last_failure = None
        self._is_current = is_current
        self._buffer = b""
        self.stats = {}
        self._context = context
        self._identity = dict(session_generation=session_generation, target_generation=target_generation,
                              target_id=context.ref if context else "")
        payload = deepcopy(config)
        self._race_host = None
        self._answered_family = None
        try:
            self._race_host = yield from resolve_peers_steps(payload, ipv6_first=self.server_ipv6_first)
            if self._race_host:
                self.log_received.emit("[amnezia][stage=address_family] first handshake goes over IPv6 and IPv4, "
                                       "the first answer wins")
            if self._cancelled():
                return False
            if payload.get("unbound"):
                # Entering through the WARP hop (under the TUN): the socket stays on the default route, which is the TUN,
                # so there is no physical interface to bind and no physical DNS; the helper needs the peers as addresses.
                for peer in ((payload.get("endpoint") or {}).get("peers") or []):
                    try:
                        ipaddress.ip_address(str((peer or {}).get("address") or "").strip())
                    except ValueError:
                        raise OSError("the server name did not resolve, so it cannot enter through the WARP hop") from None
                payload.update(interface_index=0, bootstrap_dns=[])
            else:
                payload.update((yield from physical_network_steps(_first_peer_ipv4(payload))))
            if self._cancelled():
                return False
            payload.update(session_generation=session_generation, target_generation=target_generation,
                           target_ref=self._identity["target_id"])
            if not AMNEZIA_PATH_DEFAULT.is_file():
                raise OSError("zapret-amnezia.exe is missing from the installed core bundle")
            self.diagnostic_config = capture_runtime_config(AMNEZIA_PATH_DEFAULT, payload)
            self._process.setProgram(str(AMNEZIA_PATH_DEFAULT))
            self._process.setArguments([])
            self._process.start()
            if not (yield wait_process_started(self._process, 5000)):
                raise OSError(self._process.errorString())
            encoded = json.dumps(payload, separators=(",", ":")).encode() + b"\n"
            if len(encoded) > 1024 * 1024 or self._process.write(encoded) != len(encoded):
                raise OSError("Failed to send bounded configuration to Amnezia stdin")
            deadline = time.monotonic() + 10
            while not self._relay_ready and time.monotonic() < deadline and not self._failed and not self._cancelled():
                if self._process.state() == QProcess.ProcessState.NotRunning:
                    break
                yield sleep_ms(25)
            if self._cancelled():
                yield from self.stop_steps()
                return False
            if not self._relay_ready or self._failed:
                raise OSError("Amnezia local relay did not become ready")
            # Shared sidecar seam: confirm the loopback SOCKS listener actually
            # accepts a connection before firing the handshake probe, matching
            # the Hysteria contract. relay_ready already fired, so this is an
            # immediate confirmation that tolerates a brief bind delay.
            if not (yield from wait_for_loopback_relay_steps(
                relay_port,
                should_continue=lambda: not self._failed and not self._cancelled()
                and self._process.state() != QProcess.ProcessState.NotRunning,
            )):
                if self._cancelled():
                    yield from self.stop_steps()
                    return False
                raise OSError("Amnezia local relay is not accepting loopback connections")
            if not (yield from self._ready_steps(relay_port, payload)):
                yield from self.stop_steps()
                return False
        except (OSError, ValueError, KeyError) as exc:
            if not self._failed:
                self._report("startup", str(exc))
            yield from self.stop_steps()
            return False
        self._running = True
        self.state_changed.emit(True)
        return True

    def verify_front_dns(self, config: dict) -> bool:
        # The authenticated tunnel is already running. Domain checks follow
        # the original IP probe wave, without delaying admission or doubling
        # the number of simultaneous probe sockets.
        if not self.is_running or self._cancelled():
            return False
        if self._health.active and self.stats.get("https_check") == "pending":
            self._pending_front_config = deepcopy(config)
            self.stats["front_dns_check"] = "queued"
            return True
        self._start_front_health(config)
        return True

    def _start_front_health(self, config):
        self._health.cancel()
        port = int(config["listen"].rsplit(":", 1)[1])
        executor = ThreadPoolExecutor(max_workers=3, thread_name_prefix="amnezia-health")
        futures = {executor.submit(probe_https, port, username=config["username"], password=config["password"],
                   endpoint=(name, name, path), timeout=20): name for _, name, path in PROBES}
        self.stats["front_dns_check"] = "pending"
        self._health.adopt(executor, futures, {},
            current=lambda: self.is_running and not self._cancelled(), complete=self._front_health_complete)
        return True

    def _front_health_complete(self, winner, failures):
        self.stats["front_dns_check"] = "passed" if winner else "warning"
        if winner:
            self.log_received.emit(f"[amnezia][stage=health_check] DNS/HTTPS check succeeded via {winner}")
            return
        detail = "; ".join(f"{host}: {message}" for host, message in sorted(failures.items()))
        self.log_received.emit("[amnezia][stage=health_check] WARNING: connection retained; " + redact_runtime_log(detail))
        self.warning.emit("AWG/WireGuard подключён, но проверка DNS/HTTPS по доменам не прошла. "
                          "Соединение сохранено; доступность сайтов по доменам пока не подтверждена. Подробности — в логах.")

    def _cancelled(self) -> bool:
        return self._expected or (self._is_current is not None and not self._is_current())

    def _monitor_transport_health(self, executor, futures):
        self.stats["remote_authenticated"] = True
        self.stats["https_check"] = "pending"
        self._health.adopt(executor, futures, {},
            current=lambda: self.is_running and not self._cancelled(),
            complete=self._transport_health_complete)

    def _transport_health_complete(self, winner, failures):
        self.stats["https_check"] = "passed" if winner else "warning"
        if winner:
            self.log_received.emit(f"[amnezia][stage=health_check] HTTPS check succeeded via {winner}")
        else:
            detail = "; ".join(f"{host}: {message}" for host, message in sorted(failures.items()))
            self.log_received.emit("[amnezia][stage=health_check] authenticated tunnel retained; " + redact_runtime_log(detail))
            # The AWG Noise handshake is already confirmed (peers reported a
            # handshake time), so the tunnel works. Probe destinations can be
            # filtered by an exit's policy, so their failure is not a
            # user-facing problem — do not raise a warning.
        config, self._pending_front_config = self._pending_front_config, None
        if config is not None and self.is_running and not self._cancelled():
            self._start_front_health(config)

    def _ready(self, port: int, config: dict) -> bool:
        return bool(run_steps_blocking(self._ready_steps(port, config)))

    def _ready_steps(self, port: int, config: dict) -> TransitionSteps:
        if self._failed or self._cancelled() or self._process.state() == QProcess.ProcessState.NotRunning:
            return False
        # A WireGuard handshake is sent at about 0, 5 and 10 s: 12 s covers three attempts, which a healthy server answers
        # in the first or second. Was 20 s: on a network that drops UDP the user watched «Подключение…» for 20 s per try
        # (owner report 2026-11-27, "thinking for a very long time").
        deadline = time.monotonic() + getattr(self, "handshake_wait_s", HANDSHAKE_WAIT_S)
        executor = ThreadPoolExecutor(max_workers=3, thread_name_prefix="amnezia-ready")
        transferred = False
        try:
            # One bounded wave triggers the lazy handshake and subsequently
            # becomes background diagnostics. Its destinations are not a gate
            # for a successful Noise handshake reported by the owned core.
            futures = {executor.submit(probe_https, port, username=config["username"], password=config["password"],
                                       endpoint=e, timeout=4): e[1] for e in PROBES}
            while time.monotonic() < deadline and not self._failed and not self._cancelled():
                if self._process.state() == QProcess.ProcessState.NotRunning:
                    return False
                if any(p.get("last_handshake_time_sec", 0) for p in self.stats.get("peers", [])):
                    self._monitor_transport_health(executor, futures)
                    transferred = True
                    return True
                yield sleep_ms(25)
            if not self._failed and not self._cancelled():
                failures = []
                for future, host in futures.items():
                    if future.done() and not future.cancelled():
                        error = future.exception()
                        if error is not None:
                            failures.append(f"{host}: {type(error).__name__}: {error}")
                self._report("handshake_readiness", "No authenticated handshake observed; " + "; ".join(failures))
            return False
        finally:
            if not transferred:
                executor.shutdown(wait=False, cancel_futures=True)

    def _read(self) -> None:
        self._buffer += bytes(self._process.readAllStandardOutput())
        if len(self._buffer) > 2 * 1024 * 1024:
            self._failed = True
            self._report("observer", "Amnezia output exceeded the bounded control channel")
            self.stop()
            return
        while b"\n" in self._buffer:
            line, self._buffer = self._buffer.split(b"\n", 1)
            try:
                event = json.loads(line)
                if not isinstance(event, dict):
                    raise ValueError("control event must be an object")
                # Decoder/process failures can precede reading config identity.
                # This exception is confined to the owned pre-readiness pipe.
                pre_config_failure = (
                    not self._relay_ready and event.get("stage") == "process" and
                    event.get("session_generation") == 0 and
                    event.get("target_generation") == 0 and event.get("target_ref") == ""
                )
                if not pre_config_failure and (event.get("session_generation") != self._identity["session_generation"] or
                    event.get("target_generation") != self._identity["target_generation"] or
                    event.get("target_ref") != self._identity["target_id"]):
                    continue
                stage, raw = event["stage"], event.get("raw", "")
                if stage == "stats":
                    self.stats = {**{key: self.stats[key] for key in ("remote_authenticated", "https_check", "front_dns_check") if key in self.stats}, **event}
                elif stage == "relay_ready":
                    self._relay_ready = True
                elif stage == "address_family":
                    self._family_answered(event.get("family"))
                elif stage in {"core_error", "configure", "netstack", "start", "relay", "process", "bootstrap_dns", "observer"}:
                    self._failed = True
                    self._report(stage, raw)
                elif stage in {"destination_dns", "relay_connection", "udp"}:
                    self._report(stage, raw)
                elif stage == "core" and "Handshake did not complete" in raw:
                    if "giving up" in raw:
                        self._failed = True
                        self._report("handshake_failed", raw)
                    else:
                        self._report("handshake_retry", raw)
                else:
                    self.log_received.emit(f"[amnezia][stage={stage}] {redact_runtime_log(raw)}")
            except (ValueError, KeyError, TypeError):
                self._failed = True
                self._report("observer", "Invalid Amnezia control event: " + redact_runtime_log(line.decode("utf-8", errors="replace")))

    @property
    def pinned_family(self) -> int | None:
        """Семейство, по которому сервер ответил в этой сессии (4/6), иначе ``None``."""
        return self._answered_family if self.is_running else None

    def _family_answered(self, family) -> None:
        """Сервер ответил по семейству ``family`` (4 или 6): запомнить для этого имени."""

        if family not in (4, 6):
            return
        self._answered_family = family
        label = "IPv6" if family == 6 else "IPv4"
        self.log_received.emit(f"[amnezia][stage=address_family] server answered over {label}, kept for this session")
        if self._race_host:
            server_family.MEMORY.succeeded_family(self._race_host, family)

    def _process_error(self, _error) -> None:
        if not self._expected:
            self._failed = True
            self._report("process", self._process.errorString())

    def _finished(self, exit_code, _status) -> None:
        self._cancel_health()
        self._read()
        was_running = self._running
        self._running = False
        if not self._expected and not self._failed:
            self._failed = True
            self._report("process", f"Amnezia process exited with code {exit_code}")
        if was_running:
            self.state_changed.emit(False)
        self.stopped.emit(exit_code)

    def stop(self, expected: bool = True) -> bool:
        # Синхронный драйвер — shutdown и тесты; переходы используют stop_steps().
        return bool(run_steps_blocking(self.stop_steps(expected=expected)))

    def request_stop(self, expected: bool = True) -> None:
        """Close admission now without waiting (signal handlers).

        stdin is closed for a graceful exit; a still-running core is killed
        after the same 1.5 s grace the blocking stop allows.
        """
        self._cancel_health()
        self._expected = expected
        if self._process.state() == QProcess.ProcessState.NotRunning:
            self._running = False
            return
        self._process.closeWriteChannel()
        QTimer.singleShot(1500, self._kill_if_running)

    def _kill_if_running(self) -> None:
        if self._process.state() != QProcess.ProcessState.NotRunning:
            self._process.kill()

    def stop_steps(self, expected: bool = True) -> TransitionSteps:
        self._cancel_health()
        self._expected = expected
        if self._process.state() != QProcess.ProcessState.NotRunning:
            self._process.closeWriteChannel()
            if not (yield wait_process_finished(self._process, 1500)):
                self._process.kill()
                if not (yield wait_process_finished(self._process, 1500)):
                    return False
        self._running = False
        return True

    def _cancel_health(self):
        self._health.cancel()
        self._pending_front_config = None
        for key in ("https_check", "front_dns_check"):
            if self.stats.get(key) in {"pending", "queued"}:
                self.stats[key] = "cancelled"
