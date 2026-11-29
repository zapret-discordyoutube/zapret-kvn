"""Проверка соединения (path test): вердикты, прогон, журнал, цели, шаги на реальных сокетах и зонд на подставном naive."""
from __future__ import annotations

import json
import os
import socket
import ssl
import stat
import sys
import tempfile
import textwrap
import threading
import time
import unittest
from pathlib import Path

from xray_fluent.diagnostics.path_test import log, steps, targets
from xray_fluent.network import probe_gate
from xray_fluent.diagnostics.path_test.model import (
    Attempt, Environment, Outcome, Step, Target, TargetResult, Verdict,
)
from xray_fluent.diagnostics.path_test.naive_probe import NaiveClientProbe, classify
from xray_fluent.diagnostics.path_test.runner import PathTestRunner
from xray_fluent.diagnostics.path_test.verdicts import judge

NODE = Target("aaaaaaaaaaaa", "node.example.test", 443, kind="naive")
CONTROL = Target("ep-control", "control.example.test", 443, control=True, kind="control")


def a(step, outcome):
    return Attempt(step, outcome, 5)


def result(target, *, dns=Outcome.OK, tcp=Outcome.OK, platform=None, real=None):
    platform = platform if platform is not None else [Outcome.HANDSHAKE_OK] * 12
    real = real if real is not None else [Outcome.TUNNEL_UP] * 12
    return TargetResult(target, tuple([a(Step.DNS, dns), a(Step.TCP, tcp)]
                                      + [a(Step.PLATFORM_TLS, o) for o in platform]
                                      + [a(Step.REAL_CLIENT, o) for o in real]))


HEALTHY_CONTROL = result(CONTROL)


class FakeNode:
    def __init__(self, ident, server, port, scheme):
        self.id, self.server, self.port, self.scheme = ident, server, port, scheme


class VerdictTests(unittest.TestCase):
    def test_everything_answered_is_ok(self):
        self.assertIs(judge(result(NODE), HEALTHY_CONTROL).verdict, Verdict.OK)

    def test_silent_front_with_working_control_is_silent_after_tcp(self):
        """2026-11-29: timama/timentry принимают TCP и не отвечают на hello, контрольный хост отвечает."""
        v = judge(result(NODE, platform=[Outcome.SILENT] * 12, real=[Outcome.SILENT] * 12), HEALTHY_CONTROL)
        self.assertIs(v.verdict, Verdict.SILENT_AFTER_TCP)
        self.assertEqual((v.real_answered, v.real_total), (0, 12))

    def test_failing_control_means_the_network_not_the_server(self):
        broken = result(CONTROL, tcp=Outcome.TIMEOUT, platform=[Outcome.SILENT] * 12, real=[Outcome.SILENT] * 12)
        v = judge(result(NODE, platform=[Outcome.SILENT] * 12, real=[Outcome.SILENT] * 12), broken)
        self.assertIs(v.verdict, Verdict.CONTROL_ALSO_FAILS)

    def test_some_answered_is_intermittent(self):
        mixed = result(NODE, real=[Outcome.TUNNEL_UP if i < 3 else Outcome.SILENT for i in range(12)],
                       platform=[Outcome.SILENT] * 12)
        v = judge(mixed, HEALTHY_CONTROL)
        self.assertIs(v.verdict, Verdict.INTERMITTENT)
        self.assertEqual(v.real_answered, 3)

    def test_fingerprint_dependence_is_named_both_ways(self):
        self.assertIs(judge(result(NODE, real=[Outcome.SILENT] * 12), HEALTHY_CONTROL).verdict, Verdict.FINGERPRINT_DEPENDENT)
        self.assertIs(judge(result(NODE, platform=[Outcome.SILENT] * 12), HEALTHY_CONTROL).verdict, Verdict.FINGERPRINT_DEPENDENT)

    def test_resets_are_named_separately_from_silence(self):
        cut = result(NODE, platform=[Outcome.RESET] * 12,
                     real=[Outcome.CLOSED if i % 4 == 0 else Outcome.RESET for i in range(12)])
        self.assertIs(judge(cut, HEALTHY_CONTROL).verdict, Verdict.RESET_AFTER_TCP)

    def test_tcp_never_opening_and_dns_failure(self):
        blocked = TargetResult(NODE, (a(Step.DNS, Outcome.OK),) + (a(Step.TCP, Outcome.TIMEOUT),) * 3)
        self.assertIs(judge(blocked, HEALTHY_CONTROL).verdict, Verdict.TCP_BLOCKED)
        no_net = TargetResult(CONTROL, (a(Step.TCP, Outcome.TIMEOUT),) * 3)
        self.assertIs(judge(blocked, no_net).verdict, Verdict.CONTROL_ALSO_FAILS)
        self.assertIs(judge(TargetResult(NODE, (a(Step.DNS, Outcome.DNS_FAILED),)), HEALTHY_CONTROL).verdict, Verdict.DNS_FAILED)

    def test_missing_real_client_is_not_run_never_an_invented_answer(self):
        v = judge(result(NODE, real=[Outcome.NOT_RUN] * 12), HEALTHY_CONTROL)
        self.assertIs(v.verdict, Verdict.NOT_RUN)
        self.assertEqual(v.real_answered, -1)

    def test_a_cut_connection_is_a_reset_on_every_platform(self):
        for error in (ConnectionResetError(), ConnectionAbortedError(), BrokenPipeError()):
            outcome, _detail = steps.classify_tls(error)
            self.assertIs(outcome, Outcome.RESET, type(error).__name__)

    def test_a_generic_handshake_failure_is_never_an_answer(self):
        outcome, _detail = steps.classify_tls(ssl.SSLError("handshake failure"))
        self.assertIs(outcome, Outcome.CLOSED)
        self.assertFalse(outcome.answered)


class ClassifyTests(unittest.TestCase):
    def test_classify_on_real_captured_naive_output(self):
        # настоящая строка с телефона владельца, 2026-11-29
        real = ("WARN[0011] outbound/naive[x]: naive: [1129/140640.839929:WARNING:net/tools/naive/naive_proxy_delegate.cc:193] "
                "Preamble error: ERR_TIMED_OUT")
        self.assertEqual(classify(None, [real]), (Outcome.SILENT, "ERR_TIMED_OUT"))
        self.assertIs(classify(None, [])[0], Outcome.SILENT)
        self.assertIs(classify(1, ["x ERR_PROXY_AUTH_REQUESTED"])[0], Outcome.TUNNEL_UP)
        self.assertIs(classify(1, ["x ERR_TUNNEL_CONNECTION_FAILED"])[0], Outcome.TUNNEL_UP)
        self.assertIs(classify(1, ["x ERR_CONNECTION_RESET"])[0], Outcome.RESET)
        self.assertIs(classify(1, ["x ERR_CERT_AUTHORITY_INVALID"])[0], Outcome.ALERT)
        self.assertIs(classify(None, ["Connection 0 closed: ERR_SOCKS_CONNECTION_FAILED"])[0], Outcome.SILENT)  # шум готовности
        self.assertEqual(classify(1, []), (Outcome.CLOSED, "socks_reply=1_no_error_token"))  # без кода в успех не повышается
        self.assertIs(classify(0, [])[0], Outcome.TUNNEL_UP)


class RunnerAndLogTests(unittest.TestCase):
    def test_runner_silent_host_gets_all_rounds_and_healthy_host_stops_early(self):
        calls = {"node": 0, "ok": 0}

        def real(t):
            calls["node" if t is NODE else "ok"] += 1
            return a(Step.REAL_CLIENT, Outcome.SILENT if t is NODE else Outcome.TUNNEL_UP)

        runner = PathTestRunner(
            dns=lambda t: a(Step.DNS, Outcome.OK), tcp=lambda t: a(Step.TCP, Outcome.OK),
            platform_tls=lambda t: a(Step.PLATFORM_TLS, Outcome.SILENT if t is NODE else Outcome.HANDSHAKE_OK),
            real_client=real, sleep=lambda _s: None,
        )
        done = runner.run([NODE, CONTROL])
        self.assertEqual(calls, {"node": 12, "ok": 4})
        verdict = next(v for v in done.verdicts if v.target is NODE)
        self.assertIs(verdict.verdict, Verdict.SILENT_AFTER_TCP)
        self.assertEqual(verdict.real_total, 12)

    def test_runner_unresolved_name_stops_before_any_round(self):
        calls = []
        runner = PathTestRunner(dns=lambda t: a(Step.DNS, Outcome.DNS_FAILED), tcp=lambda t: calls.append(1),
                                platform_tls=lambda t: calls.append(1), real_client=lambda t: calls.append(1),
                                sleep=lambda _s: None)
        done = runner.run([NODE])
        self.assertEqual(calls, [])
        self.assertIs(done.verdicts[0].verdict, Verdict.DNS_FAILED)

    def test_targets_default_to_one_selected_server(self):
        """Правило шлюза проверок: по кнопке — по одному серверу (требование незаметности)."""
        nodes = [FakeNode("1", "vless.example.test", 443, "vless"), FakeNode("2", "naive-a.example.test", 443, "naive"),
                 FakeNode("4", "naive-b.example.test", 8443, "naive")]
        got = targets.from_nodes(nodes, selected_id="1")
        self.assertEqual([t.host for t in got], ["cp.cloudflare.com", "vless.example.test"])
        self.assertTrue(got[0].control)
        # нет выбранного: первый naive; нет и его: первый по порядку
        self.assertEqual(targets.from_nodes(nodes)[1].host, "naive-a.example.test")
        self.assertEqual(targets.from_nodes(nodes[:1])[1].host, "vless.example.test")
        self.assertEqual(len(targets.from_nodes([])), 1)

    def test_all_servers_is_explicit_deduped_capped_and_naive_first(self):
        nodes = [FakeNode("1", "vless.example.test", 443, "vless"), FakeNode("2", "naive-a.example.test", 443, "naive"),
                 FakeNode("3", "NAIVE-A.example.test", 443, "naive"), FakeNode("4", "naive-b.example.test", 8443, "naive")]
        got = targets.from_nodes(nodes, all_servers=True)
        self.assertEqual([t.kind for t in got[1:]], ["naive", "naive", "vless"])
        self.assertEqual([t.host for t in got[1:3]], ["naive-a.example.test", "naive-b.example.test"])
        many = [FakeNode(str(i), f"h{i}.example.test", 443, "naive") for i in range(20)]
        self.assertEqual(len(targets.from_nodes(many, all_servers=True)), 1 + targets.MAX_SERVERS)
        self.assertTrue(all(len(t.ref) == 12 for t in got[1:]))

    def _runner(self, **kw):
        defaults = dict(
            dns=lambda t: a(Step.DNS, Outcome.OK), tcp=lambda t: a(Step.TCP, Outcome.OK),
            platform_tls=lambda t: a(Step.PLATFORM_TLS, Outcome.HANDSHAKE_OK),
            real_client=lambda t: a(Step.REAL_CLIENT, Outcome.TUNNEL_UP), sleep=lambda _s: None,
            gate=probe_gate.ProbeGate(),
        )
        defaults.update(kw)
        return PathTestRunner(**defaults)

    def test_servers_are_probed_one_at_a_time_with_a_pause_between_them(self):
        """Пачка одновременных рукопожатий выдала бы список подписки: хосты идут по очереди, между серверами пауза."""
        active, peak, order, pauses = [], [0], [], []

        def real(t):
            active.append(t.ref)
            peak[0] = max(peak[0], len({r for r in active}))
            order.append(t.ref)
            time.sleep(0.01)
            active.remove(t.ref)
            return a(Step.REAL_CLIENT, Outcome.TUNNEL_UP)

        servers = [Target(f"s{i}", f"s{i}.example.test", 443, kind="naive") for i in range(3)]
        runner = self._runner(real_client=real, host_pause=lambda: (pauses.append(1) or 12.0))
        runner.run([CONTROL, *servers])
        self.assertEqual(peak[0], 1, "two hosts were probed at the same time")
        # хосты идут подряд: ref не перемежаются
        grouped = [r for i, r in enumerate(order) if i == 0 or r != order[i - 1]]
        self.assertEqual(grouped, ["ep-control", "s0", "s1", "s2"])
        self.assertEqual(len(pauses), 2, "a pause between servers, none before the first and none for the control host")

    def test_every_probe_is_recorded_in_the_gate_journal(self):
        gate = probe_gate.ProbeGate()
        self._runner(gate=gate).run([CONTROL, NODE])
        kinds = [(r.kind, r.target) for r in gate.journal()]
        self.assertEqual(kinds, [(probe_gate.USER, "control.example.test"), (probe_gate.USER, "node.example.test")])
        gate.reset()
        servers = [Target(f"s{i}", f"s{i}.example.test", 443, kind="naive") for i in range(2)]
        self._runner(gate=gate).run([CONTROL, *servers])
        self.assertEqual([r.kind for r in gate.journal() if r.target.startswith("s")], [probe_gate.SWEEP, probe_gate.SWEEP])

    def test_cancel_stops_between_rounds_and_between_servers(self):
        calls = []
        stop = {"now": False}

        def real(t):
            calls.append(t.ref)
            if len(calls) == 3:
                stop["now"] = True
            return a(Step.REAL_CLIENT, Outcome.SILENT)

        servers = [Target(f"s{i}", f"s{i}.example.test", 443, kind="naive") for i in range(3)]
        done = self._runner(real_client=real, cancelled=lambda: stop["now"]).run([CONTROL, *servers])
        self.assertLessEqual(len(calls), 4, "cancel must stop the run, not just one host")
        self.assertLess(len(done.results), 4)

    def test_log_hides_host_names_unless_asked_and_has_the_rule_line(self):
        env = Environment("Zapret KVN", "0.8.142", 1_000_000.0, "Europe/Moscow", "wifi", False, "naive.exe")
        results = [result(NODE, platform=[Outcome.SILENT] * 12, real=[Outcome.SILENT] * 12), HEALTHY_CONTROL]
        verdicts = [judge(r, HEALTHY_CONTROL if r is not HEALTHY_CONTROL else None) for r in results]
        masked = log.render_text(env, results, verdicts, False)
        self.assertNotIn("node.example.test", masked)
        self.assertIn("aaaaaaaaaaaa", masked)
        for needle in ("verdict=silent_after_tcp", "real_client=0/12", "DUMMY credentials"):
            self.assertIn(needle, masked)
        self.assertIn("node.example.test:443", log.render_text(env, results, verdicts, True))
        rows = log.render_jsonl(env, results, verdicts, False)
        self.assertEqual(json.loads(rows[0])["type"], "environment")
        self.assertTrue(any(json.loads(r).get("verdict") == "silent_after_tcp" for r in rows))
        self.assertFalse(any("node.example.test" in r for r in rows))


class StepTests(unittest.TestCase):
    def test_steps_on_real_loopback_sockets(self):
        with socket.socket() as server:
            server.bind(("127.0.0.1", 0))
            server.listen(5)
            port = server.getsockname()[1]
            self.assertIs(steps.tcp("127.0.0.1", port).outcome, Outcome.OK)
            held = []
            threading.Thread(target=lambda: held.append(server.accept()[0]), daemon=True).start()
            started = time.time()
            silent = steps.platform_tls("127.0.0.1", port, timeout=0.7)
            self.assertIs(silent.outcome, Outcome.SILENT)
            self.assertGreaterEqual(time.time() - started, 0.5)
            for s in held:
                s.close()
        probe = socket.socket()
        probe.bind(("127.0.0.1", 0))
        free = probe.getsockname()[1]
        probe.close()
        # На Windows отказ закрытого порта приходит после повторов SYN (~2 с): таймаут с запасом.
        self.assertIs(steps.tcp("127.0.0.1", free, timeout=6).outcome, Outcome.REFUSED)
        self.assertIs(steps.dns("localhost").outcome, Outcome.OK)
        self.assertIs(steps.dns("no-such-host.invalid", timeout=3).outcome, Outcome.DNS_FAILED)

    def test_closing_server_is_not_called_silent_or_answered(self):
        with socket.socket() as server:
            server.bind(("127.0.0.1", 0))
            server.listen(1)
            threading.Thread(target=lambda: server.accept()[0].close(), daemon=True).start()
            attempt = steps.platform_tls("127.0.0.1", server.getsockname()[1], timeout=2)
            self.assertIn(attempt.outcome, (Outcome.CLOSED, Outcome.RESET))
            self.assertFalse(attempt.outcome.answered)


FAKE_NAIVE = textwrap.dedent('''\
    #!{python}
    import json, socket, sys
    config = json.load(open(sys.argv[1]))
    host, port = config["listen"].rsplit("@", 1)[1].rsplit(":", 1)
    print("started with proxy " + config["proxy"], flush=True)   # доказательство: секреты из конфига в строки не попадают
    srv = socket.socket(); srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind((host, int(port))); srv.listen(5)
    while True:
        c, _ = srv.accept()
        if c.recv(3) != b"\\x05\\x01\\x02": c.close(); continue
        c.sendall(b"\\x05\\x02"); c.recv(512); c.sendall(b"\\x01\\x00"); c.recv(512)
        print("ERROR: Preamble error: ERR_TUNNEL_CONNECTION_FAILED", flush=True)
        c.sendall(b"\\x05\\x01\\x00\\x01\\x00\\x00\\x00\\x00\\x00\\x00"); c.close()
''')


class ProbeTests(unittest.TestCase):
    @unittest.skipIf(os.name == "nt", "подставной naive — скрипт с shebang; на Windows проверяется настоящим naive.exe на win10")
    def test_probe_runs_the_client_with_a_config_from_helper_config_and_dummy_credentials(self):
        with tempfile.TemporaryDirectory() as tmp:
            exe = Path(tmp) / "naive"
            exe.write_text(FAKE_NAIVE.format(python=sys.executable))
            exe.chmod(exe.stat().st_mode | stat.S_IEXEC)
            runtime = Path(tmp) / "rt"
            attempt = NaiveClientProbe(exe, deadline=8.0, runtime_dir=runtime).attempt(
                Target("x", "node.example.test", 443, kind="naive"))
            self.assertIs(attempt.step, Step.REAL_CLIENT)
            self.assertEqual((attempt.outcome, attempt.detail), (Outcome.TUNNEL_UP, "ERR_TUNNEL_CONNECTION_FAILED"), attempt)
            self.assertEqual(list(runtime.glob("path_test_naive_*.json")), [], "the config with the dummy secret must not stay on disk")

    def test_probe_without_the_binary_is_not_run(self):
        with tempfile.TemporaryDirectory() as tmp:
            attempt = NaiveClientProbe(Path(tmp) / "missing.exe").attempt(NODE)
        self.assertIs(attempt.outcome, Outcome.NOT_RUN)
        self.assertEqual(attempt.detail, "client_binary_missing")
        self.assertIs(NaiveClientProbe(None).attempt(NODE).outcome, Outcome.NOT_RUN)


if __name__ == "__main__":
    unittest.main()
