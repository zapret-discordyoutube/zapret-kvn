#!/usr/bin/env python3
"""Build the pinned sing-box source with the verified full-datagram patch."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import shutil

from prepare_sing_udp_patch import extract_module, prepare, sha256


PROCESS_LOOKUP_PATCH = "singbox-process-lookup-cache.patch"
# Modules of the upstream release that the app can never ask for (owner 2026-12-22: a smaller package; docs/design/package-size.md):
# no config the app builds names them, and each is only weight (28 MB of the exe together). Naive runs on its own naive.exe, so the
# Chromium stack inside sing-box and the 9 MB libcronet.dll beside it go too (with_purego only serves that stack). What a server of
# a subscription can use stays: with_call, with_mtproxy, with_trusttunnel, with_sudoku, with_openvpn, with_openconnect, with_masque.
UNUSED_BUILD_TAGS = ("with_tailscale", "with_cloudflared", "with_acme", "with_naive_outbound", "with_usbip")
# «Маскировка», пакеты-обманки: движок common/kvndesync (тот же, что Android 0017) и опция
# маршрута `kvn_desync` для сокета VPN-сервера (беспорядок, разрез); обманка — штатный tls_spoof.
KVN_DESYNC_PATCH = "kvn-desync.patch"
# IPv6 к серверу первым: память семейства адресов (common/familymemory, тот же код, что
# Android 0020) для гонки sing-box и прямого outbound, сброс при смене сети.
ADDRESS_FAMILY_PATCH = "address-family-memory.patch"
# Вход через Cloudflare WARP (решение владельца 2026-11-25): endpoint `warp` получает `mtu` и закрытый файл аккаунта
# `profile.cache_path` (тот же код, что Android 0022), по умолчанию ходит на выданный аккаунту адрес.
WARP_ENTRY_PATCH = "warp-entry-profile.patch"
# Старт endpoint WARP с проверкой: если туннель не ответил (около четверти запусков аккаунта молчат, пока не сменится
# порт отправителя), endpoint пересобирается с новым сокетом и другим адресом аккаунта (тот же код, что Android 0023).
WARP_RECOVERY_PATCH = "warp-entry-recovery.patch"
# Смена сети доходит до WireGuard внутри endpoint WARP: обёртка передаёт InterfaceUpdated внутреннему endpoint (тот же код,
# что Android 0024), иначе после перехода Wi-Fi/мобильная сеть сокет туннеля остаётся на старой сети.
WARP_INTERFACE_PATCH = "warp-entry-interface-update.patch"
# Восемь кандидатов старта вместо четырёх и память об адресе, который ответил (решение владельца 2026-11-26: цензор
# блокирует адрес аккаунта, а другие адреса и порты WARP работают): после адреса аккаунта идут другие края WARP, удачный
# край хранится рядом с файлом аккаунта и пробуется первым (тот же код, что Android 0025).
WARP_CANDIDATES_PATCH = "warp-entry-candidates.patch"
# MASQUE как запасной вход (решение владельца 2026-11-26, «WARP не работает на мобильной сети»): оператор пропускает первые
# пакеты WireGuard и обрывает поток. После WireGuard endpoint пробует туннель MASQUE ядра (QUIC, затем HTTP/2 по TCP 443) и
# при тишине рабочего туннеля переходит на следующего кандидата (тот же код, что Android 0026).
WARP_MASQUE_PATCH = "warp-entry-masque.patch"
# Поле 2026-11-26 (диагностика Android 0.6.62): замена умершего WireGuard-туннеля ждала 30 с, потому что проверка старта
# считалась «недавним успехом», а аккаунт MASQUE ядро регистрировало само, и запрос обрывался на 7 с. Теперь тихого окна нет
# до первого настоящего соединения, а аккаунт без файла получает 20 с (тот же код, что Android 0027).
WARP_MASQUE_TIMING_PATCH = "warp-entry-masque-timing.patch"
# Поле 2026-11-26 (диагностика Android 0.6.63): оператор не пускает api.cloudflareclient.com по имени в TLS. Туннель MASQUE
# берёт имя сервера любым (проверено на настоящем Cloudflare: www.cloudflare.com, yandex.ru, example.com, QUIC и HTTP/2), поэтому
# кандидаты идут сначала с подставным именем, HTTP/2 раньше QUIC (тот же код, что Android 0028).
WARP_MASQUE_SNI_PATCH = "warp-entry-masque-sni.patch"
# Поле 2026-11-27 (диагностика Android 0.6.65, мобильная сеть): туннель WARP не пропускал трафик ни по WireGuard, ни по MASQUE на
# адресах 162.159.192.x и 162.159.198.2. Владелец: «попробовать больше диапазонов адресов и портов». Больше кандидатов: другие
# адреса блока MASQUE (HTTP/2 отвечает на 162.159.198.2-50, проверено на настоящем Cloudflare), IPv6, третий блок WireGuard
# 162.159.195.x и другие порты; после отказа WireGuard пробуется другой блок адресов, а не тот же (тот же код, что Android 0030).
WARP_MASQUE_EDGES_PATCH = "warp-entry-masque-edges.patch"
# Владелец 2026-11-27: «WARP должен пробиваться отовсюду». Другие края Cloudflare, которые сервис присылает заголовком подписки
# `zapret-warp-edges` (network/warp_edges.py), ядро получает опцией `extra_edges` endpoint-а и пробует сразу после двух первых
# адресов аккаунта: новые адреса и порты находятся без выпуска приложения (тот же код, что Android 0031).
WARP_EXTRA_EDGES_PATCH = "warp-entry-extra-edges.patch"
# Владелец 2026-11-28 (по образцу сканера awg-manager): когда первый адрес WARP не отвечает, ядро один раз пробует настоящими
# рукопожатиями WireGuard выборку адресов и портов Cloudflare (протокол/warp/scan.go) и берёт отвечающие края следующими
# кандидатами; в сети, где всё работает, ничего не отправляется (тот же код, что Android 0035).
WARP_SCAN_PATCH = "warp-entry-scan.patch"
# 2026-12-17 (owner's phone: the reserve server's check failed after a switch): the selector also stops the dials still
# in flight through the old server, so a DNS question asked again after the switch does not wait for the dead server's
# deadline (the same code as Android 0043).
SELECTOR_SWITCH_PATCH = "selector-switch-dials.patch"
# 2026-12-20 (vpnbot measurements between two Russian ISPs: ~half of new handshakes die at the joint, tied to the
# 4-tuple, so the kernel's SYN retransmits of one socket never recover): a TCP connect that stays silent gets a fresh
# socket at +1 s and +2.5 s inside the same 5 s connect timeout, the first to connect wins (the same code as Android 0044).
# It covers every server dial of sing-box, Xray's too (Xray dials through the protect relay of sing-box).
DIAL_RACE_PATCH = "dial-race.patch"
# 2026-12-22 (owner: a dead server must not be dialled by every request of every program): the app holds the `proxy`
# selector while the chosen server is silent, new connections are refused at once (the same code as Android 0045, plus
# PUT /proxies/{name}/hold of the Clash API, which is how the Windows app reaches it).
SELECTOR_HOLD_PATCH = "selector-hold.patch"
# 2026-12-22 (journals from the field: «the MASQUE outbound has no lifecycle»): since the port to the 1.14 core no MASQUE
# candidate of the WARP entry could be built, and the first one ended the walk, so a network that cuts WireGuard left the
# entry dead. The tunnel is built again, a candidate that does not build is skipped, an abandoned tunnel is always closed
# (the same code as Android 0048).
WARP_MASQUE_LIFECYCLE_PATCH = "warp-entry-masque-lifecycle.patch"
# 2026-12-24 (TUN run on win10): the `fallback` DNS server answered an asynchronous question synchronously, in the packet loop of the TUN, so
# one silent upstream held every packet for its whole timeout. The old DNS mode of the core (a `strategy` inside a DNS rule) hid it (the same
# code as Android 0051).
DNS_FALLBACK_ASYNC_PATCH = "dns-fallback-async.patch"
# 2026-12-25: `/connections` tells when the bytes of a TCP stream moved (`times`): the speed while data flows, requests and
# the waits for their answers. A total divided by the life of a connection calls every player with a full buffer slow
# (the same code as Android 0053).
FLOW_TIMES_PATCH = "flow-times.patch"
# 2026-12-25: `PUT /proxies/<selector>?keep=1` changes the server for new connections only; the open ones live on where they
# began. The app leaves a full entry this way (the same code as Android 0054).
SELECTOR_KEEP_PATCH = "selector-keep.patch"
# 2026-12-26 (owner: the app must not flood a server): the TCP connections of an outbound with `server_gate` go in turn: 300 at
# once and then 30 a second, 100 being set up, 600 open; a silent server is asked by one connection (the same code as Android
# 0059 and 0060).
SERVER_GATE_PATCH = "server-gate.patch"
# 2026-12-26 (owner: torrents stay past the VPN, one that got into it is refused without a message, one line in the journal): the
# line, said at once and then at most once a minute with the number (the same code as Android 0061).
TORRENT_REFUSED_PATCH = "torrent-refused.patch"
# 2026-12-28 (owner: «С юдп плохо работает и стримы лагают», NaiveProxy): a packet that the chosen server cannot carry is refused at
# the very first one, every time (before: after the site name was read, about a quarter of a second; Chrome waited and asked again).
# The same code as Android 0065.
PACKET_REFUSED_PATCH = "packet-refused.patch"
# The ports a `socks` outbound refuses although it carries UDP (`udp_refused_ports`): QUIC inside TCP is slower than TCP itself. On
# Android the naive outbound of the core does it (0066); here the client is a program behind a loopback SOCKS5 port.
UDP_REFUSED_PORTS_PATCH = "udp-refused-ports.patch"
# Windows keeps an ICMP refusal that comes from outside to itself (win10, 2026-12-28: it reaches the adapter, the socket hears nothing, Edge
# goes on for up to half a minute), so the first packet of a refused QUIC connection is answered in the words of QUIC: "connection refused".
QUIC_REFUSAL_PATCH = "quic-refusal.patch"
# 2026-12-29 (owner: «Когда у нас заработает UDP на наив прокси, нужно сделать так, чтобы наша программа умела с этим работать»): the
# packets of a `socks` outbound go to a client of their own (`udp_server_port`), so a call does not wait for the lost packets of a
# download in the one connection of a stock naive client. On Android the naive outbound of the core does it (0067).
UDP_OWN_PORT_PATCH = "udp-own-port.patch"
# 2026-12-29 (owner: «дальше после выпуска соберём логи и подумаем, как и что ускорить дальше»): numbers about these packets (sockets, waits,
# round trip to the exit), read and emptied by the app (GET /proxies/{name}/packets). The same counter as Android 0068.
UDP_PACKET_NUMBERS_PATCH = "udp-packet-numbers.patch"
# 2026-12-29 (owner: the newest cores for every protocol): what the author of sing-box repaired in 1.14.11 and 1.14.12, on top of the newest extended
# build, which is still 1.14.10: broken data in the TUN of Windows at high speed, its hangs and leaked connections, connections of the TUN that left
# through another adapter, slow BBR of QUIC, stuck multiplexed DNS. The same as Android 0069. Goes away with an extended build on 1.14.12 or newer.
UPSTREAM_1_14_12_PATCH = "singbox-1-14-12.patch"
# 2026-12-30: a dial with a connect timeout longer than 5 s gets more fresh sockets (4 s, 5.5 s). The app gives 7.5 s to the servers: with WebSocket
# early data Xray cannot repeat a dial that failed (the same code as Android 0075).
DIAL_RACE_LONGER_PATCH = "dial-race-longer.patch"
# 2026-12-30: an answer of the last day is handed out at once with a TTL of one second (`optimistic`), and the rules by domain need the name of the
# address for longer: at least a minute (the same code as Android 0076).
DNS_NAME_OUTLIVES_PATCH = "dns-name-outlives-stale-answer.patch"
# 2026-12-31 (the server side: «the attempt never reached the entry» and «it reached it and vanished» look the same in a report): the server gate
# remembers when a server sent its first byte, PUT and GET /entry?server=host:port of the Clash API begin the watch and read it (the same code of
# common/entryanswer as Android 0077).
ENTRY_ANSWER_PATCH = "entry-answer.patch"
# 2026-12-31 (owner: «системы должны даже короткие обрывы находить»): breaks of a running line from two seconds on are counted while data moves,
# read and emptied by the app (GET /connections/pauses). The same code of common/linepause as Android 0081.
LINE_PAUSES_PATCH = "line-pauses.patch"
# 2026-12-31 (owner: the person's own history of breaks): each break of five seconds and more with its moment and length. The same code as Android 0084.
LINE_PAUSES_EACH_PATCH = "line-pauses-each.patch"
# 2026-12-31: a break that began early in a two-second window was not counted (up to a quarter of them). The same code as Android 0085.
LINE_PAUSES_ANY_MOMENT_PATCH = "line-pauses-any-moment.patch"
# 2026-12-31 (owner: about a thousand connections for a person, never thousands): a UDP flow that the server ends at once began again with the next packet, fifty
# times a second; now it waits 1, 2, 4 s. A flow nobody has answered is kept 30 s, not 5 min. The same code as Android 0087.
UDP_FLOW_NOBODY_TAKES_PATCH = "udp-flow-nobody-takes.patch"
# 2027-01-01 (the server side: on one entry the first attempt after a pause fails, TCP opens and no report says what follows): the steps of the first
# connection of an attempt and the sockets started for it, in GET /entry. The same code of common/entryanswer as Android 0088.
ENTRY_STEPS_PATCH = "entry-steps.patch"
# 2026-12-31: a program that closed its connection before the end of the answer is no error of the journal («endpoint not connected»; Android 0082).
PROGRAM_GONE_PATCH = "program-gone.patch"
# Signs that upstream already stopped scanning the whole connection table per
# lookup (sing dev 4ca3bebe: keyed TCP owner lookup; any table cache/single-flight).
UPSTREAM_OWNER_LOOKUP_MARKERS = ("FindSocketOwner", "nsiGetTCPConnection", "singleflight")
_OWN_FILE_PREFIX = "zapret_"


class StaleProcessLookupPatch(RuntimeError):
    """The Windows process-lookup patch no longer matches the pinned upstream."""


def _git_blob_id(path: Path) -> str:
    data = path.read_bytes()
    return hashlib.sha1(b"blob %d\0" % len(data) + data).hexdigest()


def apply_process_lookup_patch(source: Path, patch: Path) -> None:
    """Apply the patch only to the exact upstream files it was written for."""
    apply_exact_patch(source, patch, what="поиск процесса", port_hint=(
        f"перенесите патч {patch.name} на новую версию или удалите его, "
        "если upstream исправил поиск сам"))


def apply_exact_patch(source: Path, patch: Path, *, what: str, port_hint: str) -> None:
    """`git apply` only onto the exact upstream blobs named in the patch's full index lines."""
    text = patch.read_text(encoding="utf-8")
    bases = re.findall(r"^diff --git a/(\S+) b/\S+\n(?:(?:new|deleted) file mode \d+\n)?index ([0-9a-f]{40})\.\.",
                       text, re.MULTILINE)
    if not bases:
        raise StaleProcessLookupPatch(f"{patch.name}: нет полных index-строк (git diff --full-index)")
    for name, blob in bases:
        target = source / name
        if blob == "0" * 40:
            if target.exists():
                raise StaleProcessLookupPatch(f"upstream изменил {what}: {name} уже существует — {port_hint}")
            continue
        actual = _git_blob_id(target) if target.is_file() else "нет файла"
        if actual != blob:
            raise StaleProcessLookupPatch(
                f"upstream изменил {what}: {name} (blob {actual}, патч написан для {blob}) — {port_hint}")
    check = subprocess.run(["git", "apply", "--check", str(patch)], cwd=source, capture_output=True, text=True)
    if check.returncode != 0:
        raise StaleProcessLookupPatch(
            f"upstream изменил {what}: git apply --check не прошёл ({check.stderr.strip()}) — {port_hint}")
    subprocess.run(["git", "apply", str(patch)], cwd=source, check=True)


def assert_process_lookup_patch_needed(*roots: Path) -> None:
    """Stop when the sources already carry an upstream owner-lookup fix."""
    for root in roots:
        for directory in (root / "common/process", root / "common/winiphlpapi"):
            if not directory.is_dir():
                continue
            for path in sorted(directory.glob("*.go")):
                if path.name.startswith(_OWN_FILE_PREFIX):
                    continue
                content = path.read_text(encoding="utf-8", errors="replace")
                for marker in UPSTREAM_OWNER_LOOKUP_MARKERS:
                    if marker in content:
                        raise StaleProcessLookupPatch(
                            f"патч {PROCESS_LOOKUP_PATCH}, вероятно, устарел: в {path.relative_to(root).as_posix()} "
                            f"есть upstream-признак «{marker}» — проверьте upstream-исправление и удалите или перенесите патч")


def assert_no_build_paths(binary: Path, *paths: Path) -> None:
    """Stop when the binary embeds a temporary build directory.

    Such a path differs per build, so the core would change in every release
    even when no source changed, and delta updates could not skip it.
    """
    data = binary.read_bytes()
    for path in paths:
        text = str(path.resolve())
        for needle in {text, text.replace("\\", "/")}:
            if needle.encode() in data or needle.encode("utf-16-le") in data:
                raise ValueError(f"{binary.name} embeds the build directory {needle}: build is not reproducible")


def build(lock_path: Path, output: Path, work: Path, go: str) -> dict:
    lock = json.loads(lock_path.read_text(encoding="utf-8"))
    pin = lock["singbox_build"]
    upstream = next(s for s in lock["sources"] if s["id"] == "sing-box-extended")
    if upstream["version"] != pin["version"]:
        raise ValueError("sing-box archive and source revision differ")
    manifest = Path(__file__).resolve().parents[1] / "core-patches/sing-udp.json"
    if sha256(manifest) != pin["udp_manifest_sha256"]:
        raise ValueError("sing-box UDP manifest differs from release lock")
    module = json.loads(subprocess.check_output(
        [go, "mod", "download", "-json", f'{pin["module"]}@{pin["version"]}'], text=True))
    if (module["Sum"] != pin["module_sum"] or module["GoModSum"] != pin["module_go_mod_sum"]
            or module["Origin"]["Hash"] != pin["commit"]
            or sha256(Path(module["Zip"])) != pin["zip_sha256"]):
        raise ValueError("sing-box source provenance mismatch")
    work.mkdir(parents=True, exist_ok=True)
    stage = Path(tempfile.mkdtemp(prefix="singbox-build-", dir=work))
    source = stage / "source"
    extract_module(module, source)
    dns_patch = manifest.parent / 'singbox-dns-fallback-warning.patch'
    subprocess.run(['git', 'apply', '--check', str(dns_patch)], cwd=source, check=True)
    subprocess.run(['git', 'apply', str(dns_patch)], cwd=source, check=True)
    shutil.copyfile(manifest.parent / 'singbox_dns_fallback_test.go', source / 'dns/transport/fallback/zapret_fallback_test.go')
    # Windows connection-owner lookup: cached raw table + shared refresh.
    process_patch = manifest.parent / PROCESS_LOOKUP_PATCH
    apply_process_lookup_patch(source, process_patch)
    shutil.copyfile(manifest.parent / 'singbox_process_lookup_test.go', source / 'common/process/zapret_pid_table_cache_test.go')
    desync_patch = manifest.parent / KVN_DESYNC_PATCH
    apply_exact_patch(source, desync_patch, what="маршрутные опции", port_hint=(
        f"перенесите патч {desync_patch.name} на новую версию sing-box"))
    family_patch = manifest.parent / ADDRESS_FAMILY_PATCH
    apply_exact_patch(source, family_patch, what="набор адресов сервера", port_hint=(
        f"перенесите патч {family_patch.name} на новую версию sing-box"))
    warp_patch = manifest.parent / WARP_ENTRY_PATCH
    apply_exact_patch(source, warp_patch, what="endpoint WARP", port_hint=(
        f"перенесите патч {warp_patch.name} на новую версию sing-box"))
    recovery_patch = manifest.parent / WARP_RECOVERY_PATCH
    apply_exact_patch(source, recovery_patch, what="старт endpoint WARP", port_hint=(
        f"перенесите патч {recovery_patch.name} на новую версию sing-box"))
    interface_patch = manifest.parent / WARP_INTERFACE_PATCH
    apply_exact_patch(source, interface_patch, what="уведомление endpoint WARP о смене сети", port_hint=(
        f"перенесите патч {interface_patch.name} на новую версию sing-box"))
    candidates_patch = manifest.parent / WARP_CANDIDATES_PATCH
    apply_exact_patch(source, candidates_patch, what="кандидаты старта endpoint WARP", port_hint=(
        f"перенесите патч {candidates_patch.name} на новую версию sing-box"))
    masque_patch = manifest.parent / WARP_MASQUE_PATCH
    apply_exact_patch(source, masque_patch, what="запасной вход MASQUE endpoint WARP", port_hint=(
        f"перенесите патч {masque_patch.name} на новую версию sing-box"))
    masque_timing_patch = manifest.parent / WARP_MASQUE_TIMING_PATCH
    apply_exact_patch(source, masque_timing_patch, what="время замены туннеля MASQUE", port_hint=(
        f"перенесите патч {masque_timing_patch.name} на новую версию sing-box"))
    masque_sni_patch = manifest.parent / WARP_MASQUE_SNI_PATCH
    apply_exact_patch(source, masque_sni_patch, what="имя сервера в TLS туннеля MASQUE", port_hint=(
        f"перенесите патч {masque_sni_patch.name} на новую версию sing-box"))
    masque_edges_patch = manifest.parent / WARP_MASQUE_EDGES_PATCH
    apply_exact_patch(source, masque_edges_patch, what="другие адреса и порты входа WARP", port_hint=(
        f"перенесите патч {masque_edges_patch.name} на новую версию sing-box"))
    extra_edges_patch = manifest.parent / WARP_EXTRA_EDGES_PATCH
    apply_exact_patch(source, extra_edges_patch, what="другие края WARP от сервиса", port_hint=(
        f"перенесите патч {extra_edges_patch.name} на новую версию sing-box"))
    scan_patch = manifest.parent / WARP_SCAN_PATCH
    apply_exact_patch(source, scan_patch, what="поиск живых краёв WARP", port_hint=(
        f"перенесите патч {scan_patch.name} на новую версию sing-box"))
    selector_patch = manifest.parent / SELECTOR_SWITCH_PATCH
    apply_exact_patch(source, selector_patch, what="переключение selector", port_hint=(
        f"перенесите патч {selector_patch.name} на новую версию sing-box"))
    dial_race_patch = manifest.parent / DIAL_RACE_PATCH
    apply_exact_patch(source, dial_race_patch, what="гонка TCP-подключения", port_hint=(
        f"перенесите патч {dial_race_patch.name} на новую версию sing-box"))
    selector_hold_patch = manifest.parent / SELECTOR_HOLD_PATCH
    apply_exact_patch(source, selector_hold_patch, what="пауза selector", port_hint=(
        f"перенесите патч {selector_hold_patch.name} на новую версию sing-box"))
    masque_lifecycle_patch = manifest.parent / WARP_MASQUE_LIFECYCLE_PATCH
    apply_exact_patch(source, masque_lifecycle_patch, what="запуск туннеля MASQUE", port_hint=(
        f"перенесите патч {masque_lifecycle_patch.name} на новую версию sing-box"))
    fallback_async_patch = manifest.parent / DNS_FALLBACK_ASYNC_PATCH
    apply_exact_patch(source, fallback_async_patch, what="асинхронный вызов DNS fallback", port_hint=(
        f"перенесите патч {fallback_async_patch.name} на новую версию sing-box"))
    flow_times_patch = manifest.parent / FLOW_TIMES_PATCH
    apply_exact_patch(source, flow_times_patch, what="времена потоков", port_hint=(
        f"перенесите патч {flow_times_patch.name} на новую версию sing-box"))
    selector_keep_patch = manifest.parent / SELECTOR_KEEP_PATCH
    apply_exact_patch(source, selector_keep_patch, what="мягкая смена сервера", port_hint=(
        f"перенесите патч {selector_keep_patch.name} на новую версию sing-box"))
    server_gate_patch = manifest.parent / SERVER_GATE_PATCH
    apply_exact_patch(source, server_gate_patch, what="очередь подключений к серверу", port_hint=(
        f"перенесите патч {server_gate_patch.name} на новую версию sing-box"))
    torrent_refused_patch = manifest.parent / TORRENT_REFUSED_PATCH
    apply_exact_patch(source, torrent_refused_patch, what="строка об отказе торренту", port_hint=(
        f"перенесите патч {torrent_refused_patch.name} на новую версию sing-box"))
    packet_refused_patch = manifest.parent / PACKET_REFUSED_PATCH
    apply_exact_patch(source, packet_refused_patch, what="отказ пакету без дороги", port_hint=(
        f"перенесите патч {packet_refused_patch.name} на новую версию sing-box"))
    udp_refused_ports_patch = manifest.parent / UDP_REFUSED_PORTS_PATCH
    apply_exact_patch(source, udp_refused_ports_patch, what="порты UDP, которые сервер не несёт", port_hint=(
        f"перенесите патч {udp_refused_ports_patch.name} на новую версию sing-box"))
    quic_refusal_patch = manifest.parent / QUIC_REFUSAL_PATCH
    apply_exact_patch(source, quic_refusal_patch, what="отказ на языке QUIC", port_hint=(
        f"перенесите патч {quic_refusal_patch.name} на новую версию sing-box"))
    udp_own_port_patch = manifest.parent / UDP_OWN_PORT_PATCH
    apply_exact_patch(source, udp_own_port_patch, what="свой порт для UDP", port_hint=(
        f"перенесите патч {udp_own_port_patch.name} на новую версию sing-box"))
    udp_packet_numbers_patch = manifest.parent / UDP_PACKET_NUMBERS_PATCH
    apply_exact_patch(source, udp_packet_numbers_patch, what="числа о пакетах UDP", port_hint=(
        f"перенесите патч {udp_packet_numbers_patch.name} на новую версию sing-box"))
    upstream_patch = manifest.parent / UPSTREAM_1_14_12_PATCH
    apply_exact_patch(source, upstream_patch, what="исправления sing-box 1.14.11 и 1.14.12", port_hint=(
        f"новая версия ядра уже содержит {upstream_patch.name}: удалите его"))
    dial_race_longer_patch = manifest.parent / DIAL_RACE_LONGER_PATCH
    apply_exact_patch(source, dial_race_longer_patch, what="гонка подключений дольше 5 с", port_hint=(
        f"перенесите патч {dial_race_longer_patch.name} на новую версию sing-box"))
    dns_name_outlives_patch = manifest.parent / DNS_NAME_OUTLIVES_PATCH
    apply_exact_patch(source, dns_name_outlives_patch, what="имя адреса после устаревшего ответа DNS", port_hint=(
        f"перенесите патч {dns_name_outlives_patch.name} на новую версию sing-box"))
    entry_answer_patch = manifest.parent / ENTRY_ANSWER_PATCH
    apply_exact_patch(source, entry_answer_patch, what="первый байт от входа", port_hint=(
        f"перенесите патч {entry_answer_patch.name} на новую версию sing-box"))
    line_pauses_patch = manifest.parent / LINE_PAUSES_PATCH
    apply_exact_patch(source, line_pauses_patch, what="короткие обрывы линии", port_hint=(
        f"перенесите патч {line_pauses_patch.name} на новую версию sing-box"))
    line_pauses_each_patch = manifest.parent / LINE_PAUSES_EACH_PATCH
    apply_exact_patch(source, line_pauses_each_patch, what="обрывы линии по одному", port_hint=(
        f"перенесите патч {line_pauses_each_patch.name} на новую версию sing-box"))
    line_pauses_any_moment_patch = manifest.parent / LINE_PAUSES_ANY_MOMENT_PATCH
    apply_exact_patch(source, line_pauses_any_moment_patch, what="обрыв в любой момент отрезка", port_hint=(
        f"перенесите патч {line_pauses_any_moment_patch.name} на новую версию sing-box"))
    program_gone_patch = manifest.parent / PROGRAM_GONE_PATCH
    apply_exact_patch(source, program_gone_patch, what="программа закрыла соединение первой", port_hint=(
        f"перенесите патч {program_gone_patch.name} на новую версию sing-box"))
    udp_flow_nobody_takes_patch = manifest.parent / UDP_FLOW_NOBODY_TAKES_PATCH
    apply_exact_patch(source, udp_flow_nobody_takes_patch, what="поток UDP, который никто не принимает", port_hint=(
        f"перенесите патч {udp_flow_nobody_takes_patch.name} на новую версию sing-box"))
    entry_steps_patch = manifest.parent / ENTRY_STEPS_PATCH
    apply_exact_patch(source, entry_steps_patch, what="шаги попытки до входа", port_hint=(
        f"перенесите патч {entry_steps_patch.name} на новую версию sing-box"))
    dependency = prepare(source, stage / "dependency", manifest, go)
    assert_process_lookup_patch_needed(source, dependency)
    # Go записывает путь замены модуля в сам exe (go version -m). Абсолютный путь
    # временной папки делал каждую сборку sing-box.exe уникальной (~33 МБ в каждом
    # обновлении); относительный от source одинаков при любой временной папке.
    replacement = os.path.relpath(dependency, source).replace(os.sep, "/")
    if not replacement.startswith("../"):
        raise ValueError(f"patched dependency must sit next to the source tree, got {replacement}")
    subprocess.run([go, "mod", "edit", f"-replace=github.com/sagernet/sing={replacement}"], cwd=source, check=True)
    subprocess.run([go, 'test', '-mod=readonly', './dns/transport/fallback', '-run', '^TestZapret', '-count=1'], cwd=source, check=True)
    subprocess.run([go, 'test', '-mod=readonly', '-ldflags=-checklinkname=0', './dns', '-run', '^TestZapret', '-count=1'], cwd=source, check=True)
    subprocess.run([go, 'test', '-mod=readonly', './common/process', '-run', '^TestZapret', '-count=1'], cwd=source, check=True)
    tags = own_build_tags((source / "release/DEFAULT_BUILD_TAGS").read_text())
    # route/rule links tfo-go, whose linkname needs the release's -checklinkname=0 (release/LDFLAGS).
    subprocess.run([go, 'test', '-mod=readonly', '-tags', tags, '-ldflags=-checklinkname=0',
                    './common/kvndesync', './route/rule', '-count=1'],
                   cwd=source, check=True, env={**os.environ, "CGO_ENABLED": "0"})
    subprocess.run([go, 'test', '-mod=readonly', './common/trafficcontrol', './protocol/group', '-count=1'], cwd=source, check=True)
    subprocess.run([go, 'test', '-mod=readonly', '-tags', tags, '-ldflags=-checklinkname=0', './route', '-run', 'Packet', '-count=1'],
                   cwd=source, check=True, env={**os.environ, "CGO_ENABLED": "0"})
    subprocess.run([go, 'test', '-mod=readonly', '-tags', tags, '-ldflags=-checklinkname=0', './common/quicrefusal', './protocol/socks', './common/packetstats', '-count=1'],
                   cwd=source, check=True, env={**os.environ, "CGO_ENABLED": "0"})
    subprocess.run([go, 'test', '-mod=readonly', './common/familymemory', './common/dialer', './common/servergate', './common/entryanswer', '-count=1'],
                   cwd=source, check=True)
    # protocol/warp links tfo-go on Windows, whose linkname needs the release's -checklinkname=0 (release/LDFLAGS).
    subprocess.run([go, 'test', '-mod=readonly', '-tags', tags, '-ldflags=-checklinkname=0', './protocol/warp', './protocol/masque', '-count=1'],
                   cwd=source, check=True, env={**os.environ, "CGO_ENABLED": "0"})
    # A real core on the real network: a dial hanging on a silent host must end at the switch (skips behind a proxy;
    # the naive-helper case runs only with NAIVE_EXECUTABLE and a real key, by hand).
    subprocess.run([go, 'test', '-mod=readonly', '-tags', tags, '-ldflags=-checklinkname=0', '.', '-run', '^TestSwitchReleases',
                    '-count=1'], cwd=source, check=True, env={**os.environ, "CGO_ENABLED": "0"})
    subprocess.run([go, 'test', '-mod=readonly', '-tags', tags, '-ldflags=-checklinkname=0', '.', './experimental/clashapi',
                    '-run', 'Held|Hold|TestChoice|EntryAnswer', '-count=1'],
                   cwd=source, check=True, env={**os.environ, "CGO_ENABLED": "0"})
    for tags_variant in ("", "with_low_memory"):
        subprocess.run([go, "test", "-mod=readonly", "-tags", tags_variant,
                        "github.com/sagernet/sing/common/network", "-run", "^TestZapret", "-count=1"],
                       cwd=source, check=True)
    flags = (source / "release/LDFLAGS").read_text().strip()
    flags += f' -X github.com/sagernet/sing-box/constant.Version={pin["version"].removeprefix("v")} -s -w -buildid='
    # Воспроизводимая сборка: без путей, без VCS-меток, без build ID, без cgo.
    reproducible_env = {**os.environ, "CGO_ENABLED": "0", "GOFLAGS": "", "GOTOOLCHAIN": "local"}
    subprocess.run([go, "build", "-mod=readonly", "-trimpath", "-buildvcs=false", "-tags", tags,
                    "-ldflags", flags, "-o", str(output.resolve()), "./cmd/sing-box"],
                   cwd=source, check=True, env=reproducible_env)
    assert_no_build_paths(output, stage, work)
    provenance = {**pin, "go": subprocess.check_output([go, "env", "GOVERSION"], text=True).strip(),
                  "goos": os.environ.get("GOOS", ""), "goarch": os.environ.get("GOARCH", ""),
                  "build_tags": tags, "binary_sha256": sha256(output),
                  "udp_patch": json.loads((dependency.parent / "provenance.json").read_text()),
                  "dns_warning_patch_sha256": sha256(dns_patch),
                  "process_lookup_patch_sha256": sha256(process_patch),
                  "kvn_desync_patch_sha256": sha256(desync_patch),
                  "address_family_patch_sha256": sha256(family_patch),
                  "warp_entry_patch_sha256": sha256(warp_patch),
                  "warp_recovery_patch_sha256": sha256(recovery_patch),
                  "warp_interface_patch_sha256": sha256(interface_patch),
                  "warp_candidates_patch_sha256": sha256(candidates_patch),
                  "warp_masque_patch_sha256": sha256(masque_patch),
                  "warp_masque_timing_patch_sha256": sha256(masque_timing_patch),
                  "warp_masque_sni_patch_sha256": sha256(masque_sni_patch),
                  "warp_masque_edges_patch_sha256": sha256(masque_edges_patch),
                  "warp_extra_edges_patch_sha256": sha256(extra_edges_patch),
                  "warp_scan_patch_sha256": sha256(scan_patch),
                  "selector_switch_patch_sha256": sha256(selector_patch),
                  "dial_race_patch_sha256": sha256(dial_race_patch),
                  "selector_hold_patch_sha256": sha256(selector_hold_patch),
                  "warp_masque_lifecycle_patch_sha256": sha256(masque_lifecycle_patch),
                  "server_gate_patch_sha256": sha256(server_gate_patch),
                  "torrent_refused_patch_sha256": sha256(torrent_refused_patch),
                  # every patch of the folder: a release compares them with its tree (check_packaged_core.py)
                  "patches": {p.name: sha256(p) for p in sorted(manifest.parent.glob("*.patch"))}}
    output.with_suffix(".build.json").write_text(json.dumps(provenance, indent=2) + "\n", encoding="utf-8")
    return provenance


def own_build_tags(upstream: str) -> str:
    """The upstream release's build tags without the modules the app has no use for."""
    tags = [tag.strip() for tag in upstream.strip().split(",") if tag.strip()]
    unknown = [tag for tag in UNUSED_BUILD_TAGS if tag not in tags]
    if unknown:
        raise ValueError(f"upstream no longer has the build tags {unknown}: look at release/DEFAULT_BUILD_TAGS and correct UNUSED_BUILD_TAGS")
    return ",".join(tag for tag in tags if tag not in UNUSED_BUILD_TAGS)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--lock", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument("--go", default="go")
    args = parser.parse_args()
    build(args.lock.resolve(), args.output.resolve(), args.work.resolve(), args.go)
