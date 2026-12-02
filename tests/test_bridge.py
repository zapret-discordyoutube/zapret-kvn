"""Мост на новое приложение: порядок шагов, откат, решения «пробовать ли».

Что здесь доказано и чего нет. Файлы — настоящие: настоящая папка, настоящий установщик-файл нужного размера и
суммы, настоящий список выпуска из настоящего сборщика ``zapret_update.manifest``. Чужой код здесь только
система Windows (задания Планировщика, процессы, реестр, запуск установщика): её заменяет ``FakeHost`` и
записывает каждый вызов. Что установщик нового приложения настоящий, что оно настоящее подтверждает себя файлом
``ok`` и что задания Планировщика меняются, доказывается не здесь, а прогоном настоящей пары на win10
(``/root/.agent-todo/zapret-kvn/``).
"""

from __future__ import annotations

import dataclasses
import importlib.util
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from xray_fluent.updates import bridge_state as bs  # noqa: E402
from xray_fluent.updates import moved_screen  # noqa: E402
from xray_fluent.updates.installer import bridge  # noqa: E402
from xray_fluent.updates.installer.plan import InstallPlan  # noqa: E402


def _load_script(name: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / f"{name}.py")
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


make_bridge_payload = _load_script("make_bridge_payload")

SETUP_NAME = "ZapretKVN-Setup-0.9.1.exe"


class FakeProcess:
    def __init__(self, alive: bool = True) -> None:
        self.alive = alive

    def poll(self):
        return None if self.alive else 1


class FakeHost(bridge.Host):
    """Система Windows, которой нет: каждое обращение записывается в ``calls``."""

    IS_WINDOWS = False

    def __init__(self, base: Path, *, build=19045, setup_exit=0, confirm=True, task=(True, True), existing=None, free=1 << 40):
        self.base = base
        self.build = build
        self.setup_exit = setup_exit
        self.confirm = confirm
        self.task = task  # (есть, включено) задание автозапуска Python-версии
        self.existing = existing
        self.free = free
        self.calls: list[tuple] = []
        self.now = 0.0
        self.new_app_running = False
        self.tasks_enabled = bool(task[1])

    def windows_build(self):
        return self.build

    def is_x64(self):
        return True

    def free_bytes(self, path):
        return self.free

    def local_app_data(self):
        return self.base / "Local"

    def roaming_app_data(self):
        return self.base / "Roaming"

    def existing_install(self):
        return self.existing

    def run(self, command, *, timeout, cwd=None):
        self.calls.append(("run", command[0].replace("\\", "/").split("/")[-1], *command[1:]))
        if command[-1:] == ["--silent"]:
            return 0
        target = Path(next(item for item in command if item.startswith("/DIR="))[5:])
        if self.setup_exit == 0:
            (target / "app").mkdir(parents=True, exist_ok=True)
            (target / "ZapretKVN.exe").write_bytes(b"launcher")
            (target / "app" / "ZapretKVN.exe").write_bytes(b"app")
        return self.setup_exit

    def schtasks(self, *arguments):
        self.calls.append(("schtasks", *arguments))
        if arguments[0] == "/Query":
            if not self.task[0]:
                return 1, ""
            return 0, (
                '<?xml version="1.0" encoding="UTF-16"?>\r\n'
                '<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">'
                "<Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>"
                f"<Settings><Enabled>{'true' if self.task[1] else 'false'}</Enabled></Settings></Task>"
            )
        if arguments[0] == "/Change":
            self.tasks_enabled = "/ENABLE" in arguments
        return 0, ""

    def current_user(self):
        return "PC\\user"

    def start(self, command, cwd, env=None):
        self.calls.append(("start", Path(command[0]).name, str(cwd)))
        if str(cwd).endswith("Zapret KVN") and self.confirm:
            self.new_app_running = True
            (Path(cwd) / "update" / "ok").write_text("0.9.1", encoding="utf-8")
        elif str(cwd).endswith("Zapret KVN"):
            self.new_app_running = True
        return FakeProcess()

    def stop_under(self, root):
        self.calls.append(("stop", str(root)))
        if str(root).endswith("Zapret KVN"):
            self.new_app_running = False
        return []

    def running_under(self, root):
        return [(1, "x")] if self.new_app_running else []

    def clock(self):
        return self.now

    def sleep(self, seconds):
        self.now += max(seconds, 1.0)


class BridgeCase(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self._tmp.cleanup)
        self.base = Path(self._tmp.name)
        self.app = self.base / "python-app"
        (self.app / "data" / "runtime").mkdir(parents=True)
        (self.app / "ZapretKVN.exe").write_bytes(b"python")
        (self.app / "data" / "state.enc").write_text('{"servers": []}', encoding="utf-8")
        (self.app / "data" / "runtime" / "app_update_attempt.json").write_text(
            json.dumps({"version": "0.8.145", "attempts": 1, "last_attempt": 1.0, "reconnect": True, "from_version": "0.8.144"}),
            encoding="utf-8",
        )
        # установщик: настоящий файл настоящего размера; описание делает настоящий инструмент выпуска
        setup = self.base / SETUP_NAME
        setup.write_bytes(bytes(range(256)) * 4096)
        payload = self.base / "payload"
        self.descriptor = make_bridge_payload.make(setup, "0.9.1", "0.9.1", payload)
        self.payload = payload
        bridge_folder = self.app / "bridge"
        bridge_folder.mkdir()
        for item in payload.iterdir():
            (bridge_folder / item.name).write_bytes(item.read_bytes())
        self.plan = InstallPlan(
            version="0.8.145",
            app_pid=0,
            app_dir=self.app,
            source_dir=self.base / "tree",
            work_dir=self.base / "work",
        )
        (self.app / "data" / "runtime").mkdir(parents=True, exist_ok=True)

    def migrate(self, **options) -> tuple[bs.BridgeState | None, FakeHost]:
        host = FakeHost(self.base, **options)
        snapshot = (self.app / "data" / "runtime" / "app_update_attempt.json").read_bytes()
        (self.app / "data" / "runtime" / "app_update_attempt.json").unlink()  # его уже прочла проверочная сборка
        state = bridge.maybe_migrate(self.plan, host=host, attempt_snapshot=snapshot)
        return state, host

    def next_root(self) -> Path:
        return self.base / "Local" / "Programs" / "Zapret KVN"


class DescriptorTests(BridgeCase):
    def test_descriptor_is_read_from_the_real_tool_output(self):
        descriptor = bridge.read_descriptor(self.app)
        self.assertEqual(descriptor.version, "0.9.1")
        self.assertEqual(descriptor.assembly, "0.9.1")
        self.assertEqual(descriptor.sha256, bridge.file_sha256(self.app / "bridge" / SETUP_NAME))

    def test_a_build_without_a_bridge_folder_is_an_ordinary_update(self):
        self.assertIsNone(bridge.read_descriptor(self.base))
        self.assertIsNone(bridge.maybe_migrate(dataclasses.replace(self.plan, app_dir=self.base), host=FakeHost(self.base)))


class MigrationTests(BridgeCase):
    def test_happy_path_installs_hints_journal_and_does_not_register_autostart(self):
        state, host = self.migrate()
        self.assertEqual((state.outcome, state.code), (bs.MIGRATED, "bmig"))
        root = self.next_root()
        # установщик: тихо, в свою папку, без ярлыка на рабочем столе, без своих /AUTOSTART и /RUN
        run = [call for call in host.calls if call[0] == "run"][0]
        self.assertEqual(run[2:], ("/S", f"/DIR={root}", "/NODESKTOP"))
        # подсказка импорта — в данные нового приложения; Python-данные не тронуты
        hint = json.loads((host.base / "Roaming" / "ZapretKVN-next" / "import-from-python.json").read_text("utf-8"))
        self.assertEqual(hint, {"data": str(self.app / "data")})
        self.assertEqual((self.app / "data" / "state.enc").read_text("utf-8"), '{"servers": []}')
        # запись «применено»: ключи как у AppSwap.Write нового приложения
        journal = json.loads((root / "update" / "journal.json").read_text("utf-8"))
        self.assertEqual(journal, {"phase": "swapped", "version": "0.9.1", "attempts": 0, "bad_version": "", "apply_at": ""})
        # автозапуск Python-версии выключен, свой задания мост не создаёт
        self.assertIn(("schtasks", "/Change", "/TN", bridge.PYTHON_TASK_NAME, "/DISABLE"), host.calls)
        self.assertFalse([call for call in host.calls if call[:2] == ("schtasks", "/Create")])
        self.assertTrue(state.autostart_was_on)
        self.assertEqual(bs.load(self.app).outcome, bs.MIGRATED)
        self.assertTrue(bs.moved_away(self.app))
        # новое приложение запущено без --tray: окно с переносом данных должно быть видно
        start = [call for call in host.calls if call[0] == "start"][0]
        self.assertEqual(start[1:], ("ZapretKVN.exe", str(root)))

    def test_autostart_that_was_off_is_not_touched(self):
        _state, host = self.migrate(task=(True, False))
        self.assertFalse([call for call in host.calls if call[:2] == ("schtasks", "/Change")])
        self.assertFalse((host.base / "Roaming" / "ZapretKVN-next" / "settings.json").exists())

    def test_autostart_that_was_on_goes_into_the_first_settings_of_the_new_app_and_is_removed_on_rollback(self):
        _state, host = self.migrate()
        settings = host.base / "Roaming" / "ZapretKVN-next" / "settings.json"
        self.assertEqual(json.loads(settings.read_text("utf-8")), {"LaunchOnStartup": True})
        settings.unlink()
        (self.app / "data" / "runtime" / "bridge_state.json").unlink()
        (self.app / "data" / "runtime" / "app_update_attempt.json").write_text("{}", encoding="utf-8")
        _state, host = self.migrate(setup_exit=0, confirm=False)
        self.assertFalse((host.base / "Roaming" / "ZapretKVN-next" / "settings.json").exists())

    def test_existing_newer_app_means_no_migration_and_nothing_changed(self):
        state, host = self.migrate(existing=(Path("C:/Apps/Zapret KVN"), "0.9.2"))
        self.assertEqual((state.outcome, state.code), (bs.SKIPPED, "bnewer"))
        self.assertFalse([call for call in host.calls if call[0] in ("run", "stop", "start")])

    def test_old_windows_disk_hash_and_missing_files_skip_without_touching_anything(self):
        cases = {
            "bos": dict(build=17000),
            "bdisk": dict(free=1024),
        }
        for code, options in cases.items():
            with self.subTest(code=code):
                (self.app / "data" / "runtime" / "bridge_state.json").unlink(missing_ok=True)
                state, host = self.migrate(**options)
                self.assertEqual((state.outcome, state.code), (bs.SKIPPED, code))
                self.assertFalse([call for call in host.calls if call[0] in ("run", "stop", "start", "schtasks")])
                (self.app / "data" / "runtime" / "app_update_attempt.json").write_text("{}", encoding="utf-8")

    def test_wrong_hash_is_skipped_before_python_is_stopped(self):
        setup = self.app / "bridge" / SETUP_NAME
        setup.write_bytes(setup.read_bytes()[:-1] + b"\x00")  # тот же размер, другой байт
        state, host = self.migrate()
        self.assertEqual((state.outcome, state.code), (bs.SKIPPED, "bhash"))
        self.assertFalse([call for call in host.calls if call[0] in ("run", "stop", "start")])

    def test_setup_exit_code_rolls_back_everything_and_restarts_python(self):
        state, host = self.migrate(setup_exit=1)
        self.assertEqual((state.outcome, state.code), (bs.ROLLED_BACK, "bsetup"))
        # автозапуск возвращён как был, подсказки нет, Python-приложение запущено, запись о попытке возвращена
        self.assertIn(("schtasks", "/Change", "/TN", bridge.PYTHON_TASK_NAME, "/ENABLE"), host.calls)
        self.assertTrue(host.tasks_enabled)
        self.assertFalse((host.base / "Roaming" / "ZapretKVN-next" / "import-from-python.json").exists())
        self.assertEqual([call for call in host.calls if call[0] == "start"][-1][1:], ("ZapretKVN.exe", str(self.app)))
        self.assertTrue((self.app / "data" / "runtime" / "app_update_attempt.json").is_file())
        self.assertFalse(bs.moved_away(self.app))
        self.assertEqual((self.app / "data" / "state.enc").read_text("utf-8"), '{"servers": []}')

    def test_no_confirmation_in_three_minutes_rolls_back(self):
        state, host = self.migrate(confirm=False)
        self.assertEqual((state.outcome, state.code), (bs.ROLLED_BACK, "bnoconf"))
        self.assertTrue(host.tasks_enabled)
        self.assertGreaterEqual(host.now, bridge.CONFIRM_WAIT_S)
        # установленное с нуля новое приложение убрано его же командой, запущенное остановлено
        self.assertIn(("run", "ZapretKVN.exe", "--uninstall", "--silent"), host.calls)
        self.assertFalse(host.new_app_running)

    def test_a_dead_new_app_fails_fast_without_waiting_the_full_three_minutes(self):
        host = FakeHost(self.base, confirm=False)
        host.start = lambda command, cwd, env=None: FakeProcess() if str(cwd) == str(self.app) else FakeProcess(False)
        snapshot = (self.app / "data" / "runtime" / "app_update_attempt.json").read_bytes()
        state = bridge.maybe_migrate(self.plan, host=host, attempt_snapshot=snapshot)
        self.assertEqual((state.outcome, state.code), (bs.ROLLED_BACK, "bstart"))
        self.assertLess(host.now, bridge.CONFIRM_WAIT_S)

    def test_one_attempt_per_bridge_version(self):
        self.migrate(setup_exit=1)
        again = bridge.maybe_migrate(self.plan, host=FakeHost(self.base))
        self.assertIsNone(again)
        # следующая версия моста пробует снова
        later = dataclasses.replace(self.plan, version="0.8.146")
        self.assertIsNotNone(bridge.maybe_migrate(later, host=FakeHost(self.base, setup_exit=1)))

    def test_a_person_who_returned_is_never_asked_again(self):
        state, _host = self.migrate()
        moved_screen.return_to_python(self.app, state, FakeHost(self.base))
        later = dataclasses.replace(self.plan, version="0.8.146")
        self.assertIsNone(bridge.maybe_migrate(later, host=FakeHost(self.base)))


class VersionTests(unittest.TestCase):
    def test_three_and_four_part_spellings_are_one_version(self):
        self.assertTrue(bridge.same_version("0.9.1", "0.9.1.0"))
        self.assertTrue(bridge.same_version("0.9.1.0", "0.9.1"))
        self.assertFalse(bridge.same_version("0.9.1", "0.9.1.1"))
        self.assertFalse(bridge.same_version("", ""))


class StateAndScreenTests(BridgeCase):
    def test_arrival_report_says_the_version_arrived_and_carries_the_bridge_code(self):
        state, _host = self.migrate()
        snapshot = json.dumps({"version": "0.8.145", "attempts": 1, "last_attempt": 5.0, "reconnect": True, "from_version": "0.8.144", "granted_at": 1.0, "via": "files", "dl_kib": 12}).encode()
        params = bridge.arrival_params(self.plan, state, snapshot, now=61.0)
        self.assertEqual(params, {"prev": "0.8.144", "took": "60", "via": "files", "dl": "12", "bridge": "bmig"})

    def test_report_params_are_sent_once(self):
        self.migrate(setup_exit=1)
        self.assertEqual(bs.report_params(self.app), {"bridge": "bsetup"})
        bs.mark_reported(self.app)
        self.assertEqual(bs.report_params(self.app), {})

    def test_screen_is_pending_only_after_a_successful_migration(self):
        self.assertIsNone(moved_screen.pending(self.app))
        self.migrate(setup_exit=1)
        self.assertIsNone(moved_screen.pending(self.app))
        (self.app / "data" / "runtime" / "bridge_state.json").unlink()
        self.migrate()
        self.assertIsNotNone(moved_screen.pending(self.app))

    def test_return_button_turns_python_autostart_back_on_and_retires_the_new_app(self):
        state, host = self.migrate()
        host2 = FakeHost(self.base)
        moved_screen.return_to_python(self.app, state, host2)
        self.assertIn(("stop", str(self.next_root())), host2.calls)
        self.assertIn(("schtasks", "/Delete", "/TN", bridge.NEXT_TASK_NAME, "/F"), host2.calls)
        self.assertEqual(bs.load(self.app).outcome, bs.RETURNED)
        self.assertFalse(bs.moved_away(self.app))  # автозапуск Python-версии снова может сверяться

    def test_open_button_does_not_start_a_second_copy(self):
        state, _host = self.migrate()
        running = FakeHost(self.base)
        running.new_app_running = True
        self.assertTrue(moved_screen.open_new_app(state, running))
        self.assertFalse([call for call in running.calls if call[0] == "start"])
        idle = FakeHost(self.base)
        self.assertTrue(moved_screen.open_new_app(state, idle))
        self.assertEqual([call for call in idle.calls if call[0] == "start"][0][1], "ZapretKVN.exe")

    def test_an_interrupted_migration_is_repaired_on_the_next_python_start(self):
        state = bs.BridgeState(outcome="inprogress", attempted_version="0.8.145", autostart_was_on=True)
        bs.save(self.app, state)
        host = FakeHost(self.base)
        self.assertTrue(bridge.recover_interrupted(self.app, host))
        self.assertIn(("schtasks", "/Change", "/TN", bridge.PYTHON_TASK_NAME, "/ENABLE"), host.calls)
        self.assertEqual((bs.load(self.app).outcome, bs.load(self.app).code), (bs.ROLLED_BACK, "bcrash"))
        self.assertFalse(bridge.recover_interrupted(self.app, host))


class PythonTaskXmlTests(unittest.TestCase):
    def test_enabled_flag_is_read_from_settings_not_from_the_trigger(self):
        template = (
            '<?xml version="1.0" encoding="UTF-16"?>\r\n'
            '<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">'
            "<Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>"
            "<Settings><Enabled>{flag}</Enabled></Settings></Task>"
        )

        class Host(bridge.Host):
            def __init__(self, text):
                self.text = text

            def schtasks(self, *arguments):
                return 0, self.text

        self.assertEqual(bridge.python_task_state(Host(template.format(flag="true"))), (True, True))
        self.assertEqual(bridge.python_task_state(Host(template.format(flag="false"))), (True, False))


class ReleaseToolsTests(BridgeCase):
    def test_runner_accepts_the_real_payload_and_the_signed_list_names_it(self):
        runner = _load_script("release_windows")
        bridge_info = runner.validate_bridge_dir(self.payload)
        from zapret_update import manifest

        tree = self.base / "tree-real"
        (tree / "bridge").mkdir(parents=True)
        for item in self.payload.iterdir():
            (tree / "bridge" / item.name).write_bytes(item.read_bytes())
        (tree / "ZapretKVN.exe").write_bytes(b"python exe")
        built = manifest.build(product="zapret-kvn", channel="stable", version="0.8.145", key="kvn-2026a", tree=tree)
        runner.verify_bridge_in_list(built["files"], bridge_info)
        with self.assertRaises(runner.ReleaseError):
            runner.verify_bridge_in_list(built["files"], None)
        wrong = {**bridge_info, "sha256": "0" * 64}
        with self.assertRaises(runner.ReleaseError):
            runner.verify_bridge_in_list(built["files"], wrong)

    def test_held_cores_equal_the_latest_release_of_this_line(self):
        """Real repository data: the lock and core inputs of HEAD against the real tag of the latest release."""
        runner = _load_script("release_windows")
        try:
            tag = runner.latest_stable_tag()
        except runner.ReleaseError:
            self.skipTest("no release tag in this checkout")
        if subprocess.run(["git", "rev-parse", "-q", "--verify", tag], cwd=ROOT, capture_output=True).returncode:
            self.skipTest("tag not fetched")
        runner.verify_cores_held()

    def test_runner_refuses_a_payload_with_a_stray_file_or_a_changed_setup(self):
        runner = _load_script("release_windows")
        (self.payload / "extra.txt").write_text("x", encoding="utf-8")
        with self.assertRaises(runner.ReleaseError):
            runner.validate_bridge_dir(self.payload)
        (self.payload / "extra.txt").unlink()
        setup = self.payload / SETUP_NAME
        setup.write_bytes(setup.read_bytes() + b"1")
        with self.assertRaises(runner.ReleaseError):
            runner.validate_bridge_dir(self.payload)

    def test_build_stages_the_payload_and_checks_it(self):
        spec = importlib.util.spec_from_file_location("kvn_build", ROOT / "build.py")
        build = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(build)
        app_dir = self.base / "dist" / "ZapretKVN"
        app_dir.mkdir(parents=True)
        self.assertFalse(build.stage_bridge_payload(self.base / "no-such-folder", app_dir))
        self.assertTrue(build.stage_bridge_payload(self.payload, app_dir))
        self.assertEqual((app_dir / "bridge" / SETUP_NAME).read_bytes(), (self.payload / SETUP_NAME).read_bytes())
        broken = self.base / "broken"
        broken.mkdir()
        (broken / "bridge.json").write_text(json.dumps({**self.descriptor, "sha256": "1" * 64}), encoding="utf-8")
        (broken / SETUP_NAME).write_bytes((self.payload / SETUP_NAME).read_bytes())
        with self.assertRaises(RuntimeError):
            build.stage_bridge_payload(broken, self.base / "other")


if __name__ == "__main__":
    unittest.main()
